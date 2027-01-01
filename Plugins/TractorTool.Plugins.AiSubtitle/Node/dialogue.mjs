export const batchSize = 12;

export function* batches(segments) {
    for (let start = 0; start < segments.length;) {
        if (!segments[start].translate) {
            start++;
            continue;
        }
        let end = start, length = 0, boundary = start;
        while (end < segments.length && segments[end].translate) {
            const row = segments[end];
            if (end > start && (row.pauseMs >= 6000 || (end - start >= 5 && row.pauseMs >= 1800))) break;
            if (end - start === batchSize || (end > start && length + row.text.length > 800)) {
                if (boundary > start) end = boundary;
                break;
            }
            length += row.text.length;
            end++;
            if (end - start >= 8 && /[。！？.!?…]["'」』”）)]*\s*$/u.test(row.text)) boundary = end;
        }
        yield [start, end];
        start = end;
    }
}

function reference(row) {
    return row.reviewed ? [row.text, row.reviewed] : row.text;
}

// In Latin names a substring is not a mention (May / Maybe). Japanese and Chinese
// names often touch the next word, so only enforce boundaries on Latin ends.
function namePattern(name) {
    const left = /^\p{Script=Latin}/u.test(name) ? '(?<![\\p{Script=Latin}\\d])' : '';
    const right = /\p{Script=Latin}$/u.test(name) ? '(?![\\p{Script=Latin}\\d])' : '';
    return new RegExp(left + RegExp.escape(name) + right, 'u');
}

export async function analyze({ segments, source, target }, countTokens, ask) {
    const terms = new Map();
    const summaries = new Array(segments.length);
    let previous = '';
    for (let start = 0; start < segments.length;) {
        let end = start, size = 0;
        const lines = [];
        while (end < segments.length) {
            const line = (segments[end].pauseMs >= 1800 ? '\n' : '') + JSON.stringify(reference(segments[end]));
            const tokens = countTokens(line) + 1;
            if (size + tokens > 2300) {
                if (end === start) end++; // Skip an oversized edit only during this optional pass.
                break;
            }
            lines.push(line);
            size += tokens;
            end++;
        }
        const result = lines.length ? await ask(
            `阅读${source}对白，为翻译成${target}准备参考。双元素数组为[原文,人工译文]，优先沿用人工译名。` +
            'terms 只收录对白里重复出现的人名、地名、项目名等专有名词，' +
            `格式为 [[原名,${target}译名]]，原名逐字摘自本段，不要混淆读音相近的不同名称，无则留空。summary 用关键词概括话题与语气，不写事件，不推测。只输出 JSON。\n` +
            (previous ? `上段背景：${previous}\n` : '') + `本段对白：\n${lines.join('\n')}`, start) : null;
        previous = result?.summary?.trim().slice(0, 160) ?? '';
        summaries.fill(previous, start, end);
        const section = segments.slice(start, end);
        for (const [original, translation] of result?.terms ?? []) {
            const name = original.trim(), value = translation.trim();
            if (name.length < 2 || name.length > 40 || !value || value.length > 60 || terms.has(name)) continue;
            const pattern = namePattern(name);
            if (!section.some(row => pattern.test(row.text))) continue;
            const mentions = segments.filter(row => pattern.test(row.text));
            const translated = namePattern(value);
            if (mentions.length < 2 || mentions.some(row => row.reviewed && !translated.test(row.reviewed))) continue;
            terms.set(name, { pattern, value, translated });
        }
        start = end;
    }
    return { summaries, terms };
}

function nearby(segments, index, direction) {
    const rows = [];
    let size = 0;
    for (let i = index; segments[i] && rows.length < 6; i += direction) {
        if (segments[direction > 0 ? i : i + 1].pauseMs >= 6000) break;
        const row = reference(segments[i]);
        size += JSON.stringify(row).length;
        if (size > 360) break;
        rows.push(row);
    }
    return direction < 0 ? rows.reverse() : rows;
}

export function translationPrompt(request, guide, start, end, retry, compact = false) {
    const { source, target, segments } = request;
    const rows = segments.slice(start, end);
    const input = Object.fromEntries(rows.map((row, i) => [i + 1, row.text]));
    const notes = [];
    if (!compact) {
        const summary = guide?.summaries[start];
        if (summary) notes.push(`背景：${summary}`);
        const terms = [];
        for (const [name, { pattern, value }] of guide?.terms ?? [])
            if (rows.some(row => pattern.test(row.text))) terms.push([name, value]);
        if (terms.length) notes.push(`参考译名：${JSON.stringify(terms)}`);
        const before = nearby(segments, start - 1, -1), after = nearby(segments, end, 1);
        if (before.length) notes.push(`前文：${JSON.stringify(before)}`);
        if (after.length) notes.push(`后文：${JSON.stringify(after)}`);
    }
    return `将待译 JSON 中的${source}对白翻译为${target}，结合前后问答判断省略、指代、接受或婉拒，译为自然口语，忠于原意，不添情节。` +
        '保留所有键，逐条翻译，不合并。只输出译文 JSON。\n' +
        (retry ? '请仔细核对专名、数字和语义完整性。\n' : '') +
        (notes.length ? `以下仅作参考，优先沿用[原文,人工译文]中的译名：\n${notes.join('\n')}\n` : '') +
        `待译 JSON：\n${JSON.stringify(input)}`;
}

// Only flag clear omissions or a conflicting name. Never replace names mechanically.
export function needsReview(row, text, guide) {
    if (row.text.trim().length >= 24 && text.length <= 2) return true;
    for (const { pattern, translated } of guide?.terms.values() ?? [])
        if (pattern.test(row.text) && !translated.test(text)) return true;
    return false;
}
