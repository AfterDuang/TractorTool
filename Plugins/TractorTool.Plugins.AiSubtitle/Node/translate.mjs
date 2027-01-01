import { closeSync, fsyncSync, openSync, readFileSync, symlinkSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { analyze, batches, batchSize, needsReview, translationPrompt } from './dialogue.mjs';

const [, , environmentModules, modelPath, requestPath, outputPath] = process.argv;
const writeError = '无法写入翻译结果，请检查数据目录权限和磁盘空间。';
let failure = '翻译请求无效，请检查字幕原文和目标语言。';

function readRequest() {
    const { sourceLanguage, targetLanguage, segments } = JSON.parse(readFileSync(requestPath, 'utf8').replace(/^\uFEFF/, ''));
    const target = new Map([['zh', '简体中文'], ['en', '英语'], ['ja', '日语']]).get(targetLanguage);
    if (!target || !Array.isArray(segments) || !segments.length) throw new Error(failure);
    const ids = new Set();
    for (const { id, text, translate } of segments) {
        if (!Number.isSafeInteger(id) || ids.has(id) || typeof text !== 'string' || !text.trim() ||
            typeof translate !== 'boolean') throw new Error(failure);
        ids.add(id);
    }
    const source = /^[a-z]{2,3}$/.test(sourceLanguage)
        ? new Intl.DisplayNames('zh', { type: 'language' }).of(sourceLanguage) : '';
    return { source, target, segments };
}

// Fixed local keys keep generations short and prohibit skipped, repeated or invented IDs.
function translationGrammar(llama, count) {
    const keys = Array.from({ length: count }, (_, i) =>
        JSON.stringify((i ? ',' : '{') + JSON.stringify(String(i + 1)) + ':') + ' str');
    const string = String.raw`str ::= "\"" ([^"\\\x00-\x1F] | "\\" ["\\/bfnrt])* "\""`;
    return llama.createGrammar({ grammar: 'root ::= ' + keys.join(' ') + ' "}"\n' + string + '\n' });
}

async function translate() {
    const request = readRequest();
    const { segments } = request;
    const started = performance.now();
    // GGML loads backend DLLs by path. Keep the junction in the job folder, outside the managed environment.
    failure = '无法创建翻译组件的短路径，请检查系统临时目录是否允许创建目录联接。';
    const modules = join(dirname(requestPath), 'node_modules');
    symlinkSync(environmentModules, modules, 'junction');

    failure = '无法加载翻译组件，请在外部依赖中修复 Node 环境。';
    const entry = createRequire(import.meta.url).resolve(join(modules, 'node-llama-cpp'));
    const { getLlama, LlamaLogLevel, LlamaChatSession, QwenChatWrapper } = await import(pathToFileURL(entry));

    failure = 'Vulkan 运行库加载失败，请检查 Node 环境中的 Vulkan 组件和显卡驱动。';
    await using llama = await getLlama({
        gpu: 'vulkan',
        build: 'never',
        skipDownload: true,
        logLevel: LlamaLogLevel.disabled,
        progressLogs: false
    });
    failure = '未找到可用的 Vulkan 显卡，请检查显卡驱动后重试。';
    const devices = await llama.getGpuDeviceNames();
    if (llama.gpu !== 'vulkan' || !devices.length) throw new Error(failure);

    failure = '无法将翻译模型加载到 GPU，请确认模型版本并释放显存后重试。';
    await using model = await llama.loadModel({ modelPath, gpuLayers: 'max' });
    if (!(model.gpuLayers > 0)) throw new Error(failure);
    await using context = await model.createContext({ contextSize: 4096 });

    failure = '无法初始化翻译会话，请检查翻译模型并重试。';
    using session = new LlamaChatSession({
        contextSequence: context.getSequence(),
        systemPrompt: '',
        // Index-Translate uses the Qwen 3.5 template with enable_thinking disabled.
        chatWrapper: new QwenChatWrapper({ variation: '3.5', thoughts: 'discourage' })
    });
    const ready = performance.now();
    const countTokens = text => model.tokenize(text).length;
    const grammars = new Map();
    let inferenceMs = 0, firstMs = 0, outputTokens = 0, calls = 0;
    let analysisMs = 0, retries = 0, retryMs = 0;
    async function prompt(input, grammar, maxTokens, retry = false) {
        session.resetChatHistory();
        const meter = session.sequence.tokenMeter;
        const state = meter.getState();
        const before = performance.now();
        let first;
        const result = await session.promptWithMeta(input, {
            temperature: 0, maxTokens, grammar,
            onToken(tokens) { if (tokens.length) first ??= performance.now(); }
        });
        const elapsed = performance.now() - before;
        calls++;
        inferenceMs += elapsed;
        firstMs += first === undefined ? elapsed : first - before;
        outputTokens += meter.diff(state).usedOutputTokens;
        if (retry) {
            retries++;
            retryMs += elapsed;
        }
        if (result.stopReason === 'maxTokens') return null;
        try { return JSON.parse(result.responseText); }
        catch { return null; }
    }

    let guide;
    // A small repair should not pay for a second pass over the entire film.
    const pendingCount = segments.filter(row => row.translate).length;
    if (pendingCount > batchSize && pendingCount * 2 >= segments.length) {
        failure = '分析字幕语境失败，请检查翻译模型和显存后重试。';
        const grammar = await llama.createGrammarForJsonSchema({
            type: 'object', properties: {
                terms: { type: 'array', maxItems: 8, items: {
                    type: 'array', prefixItems: [{ type: 'string' }, { type: 'string' }], minItems: 2, maxItems: 2
                } },
                summary: { type: 'string' }
            }
        });
        guide = await analyze(request, countTokens, (input, start) => {
            console.log(`CONTEXT ${start}`);
            return prompt(input, grammar, 384);
        });
        analysisMs = inferenceMs;
    }
    console.log('READY');
    failure = writeError;
    const output = openSync(outputPath, 'wx');
    const flagged = [];
    let completed = 0;
    function save(rows) {
        failure = writeError;
        writeFileSync(output, rows.map(row => JSON.stringify(row) + '\n').join(''));
        fsyncSync(output);
        completed += rows.length;
        console.log(`PROGRESS ${completed}`);
    }
    async function translateLines(start, end, retry) {
        const count = end - start;
        const maxTokens = 1536;
        const budget = context.contextSize - maxTokens - 64;
        let input = translationPrompt(request, guide, start, end, retry);
        if (countTokens(input) > budget) {
            if (count > 1) return null;
            input = translationPrompt(request, null, start, end, retry, true);
            if (countTokens(input) > budget) {
                failure = `第 ${segments[start].id} 条字幕过长，请缩短原文后再翻译。`;
                throw new Error(failure);
            }
        }
        failure = `从第 ${segments[start].id} 条开始的字幕翻译失败，请重试未完成的部分。`;
        if (!grammars.has(count)) grammars.set(count, await translationGrammar(llama, count));
        return prompt(input, grammars.get(count), maxTokens, retry);
    }

    async function translateRange(start, end, retry = false) {
        const translated = await translateLines(start, end, retry);
        if (!translated && end - start > 1) {
            const middle = start + Math.floor((end - start) / 2);
            await translateRange(start, middle, true);
            await translateRange(middle, end, true);
            return;
        }
        const accepted = [], pending = [];
        for (let i = start; i < end; i++) {
            const row = segments[i];
            const text = translated?.[i - start + 1]?.trim();
            if (!text || needsReview(row, text, guide)) pending.push({ i, text });
            else accepted.push({ id: row.id, text });
        }
        if (accepted.length) save(accepted);
        for (const { i, text } of pending) {
            const row = segments[i];
            const revised = (await translateLines(i, i + 1, true))?.[1]?.trim();
            if (!revised && !text) throw new Error(failure);
            // The glossary is inferred. A failed review must not discard a usable first translation.
            const unresolved = !revised || needsReview(row, revised, guide);
            if (unresolved) flagged.push(row.id);
            save([{ id: row.id, text: unresolved && text ? text : revised }]);
        }
    }
    try {
        for (const [start, end] of batches(segments)) await translateRange(start, end);
    } finally {
        closeSync(output);
        const seconds = ms => (ms / 1000).toFixed(2);
        if (flagged.length)
            console.log(`STATS 建议人工校对 ${flagged.length} 条，字幕编号 ${flagged.slice(0, 10).join('、')}${flagged.length > 10 ? '…' : ''}`);
        if (calls) console.log(`STATS 翻译准备 ${seconds(ready - started)} 秒 · 推理 ${seconds(inferenceMs)} 秒` +
            `（语境 ${seconds(analysisMs)} 秒，复核与重试 ${retries} 次 / ${seconds(retryMs)} 秒）` +
            ` · 共 ${calls} 次 · 平均首 token ${Math.round(firstMs / calls)} ms` +
            ` · 输出 ${outputTokens} token，含输入处理 ${(1000 * outputTokens / inferenceMs).toFixed(1)} token/s`);
    }
    return `Vulkan · GPU ${model.gpuLayers} 层 · 可见设备 ${devices.join('、').replace(/[\r\n]+/g, ' ')}`;
}

try {
    console.log(`DEVICE ${await translate()}`);
} catch {
    console.error(`SUBTITLE_ERROR: ${failure}`);
    process.exitCode = 1;
}
