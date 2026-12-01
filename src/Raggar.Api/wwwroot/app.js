// Raggar dev console. Vanilla JS on purpose: no build step, no framework, so the API can be
// exercised the moment the process starts.

const state = { token: null, spaceId: null, conversationId: null, busy: false };

const $ = (id) => document.getElementById(id);
const show = (el, text) => { el.textContent = text || ''; };

function emptyItem(text) {
    const node = document.createElement('div');
    node.className = 'muted';
    node.textContent = text;
    return node;
}

function api(path, options = {}) {
    return fetch(path, {
        ...options,
        headers: {
            'Content-Type': 'application/json',
            ...(state.token ? { Authorization: `Bearer ${state.token}` } : {}),
            ...(options.headers || {}),
        },
    });
}

async function login() {
    show($('chatErr'), '');
    const response = await fetch('/api/auth/dev-token', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-Dev-Secret': $('secret').value },
        body: JSON.stringify({ tenantId: $('tenant').value }),
    });

    if (!response.ok) {
        $('who').textContent = `登录失败 (${response.status})`;
        return;
    }

    state.token = (await response.json()).accessToken;
    $('who').textContent = `已登录：${$('tenant').value}`;
    await loadSpaces();
}

async function loadSpaces() {
    const response = await api('/api/spaces');
    if (!response.ok) return;

    const spaces = await response.json();
    const select = $('space');
    select.replaceChildren();

    for (const space of spaces) {
        const option = document.createElement('option');
        option.value = space.id;
        option.textContent = `${space.name} · ${space.maxTokens}/${space.overlapTokens}`;
        select.appendChild(option);
    }

    if (spaces.length === 0) {
        const option = document.createElement('option');
        option.value = '';
        option.textContent = '（还没有空间）';
        select.appendChild(option);
    }

    state.spaceId = select.value || null;
    await loadDocuments();
}

async function createSpace() {
    const name = prompt('空间名称');
    if (!name) return;

    const response = await api('/api/spaces', { method: 'POST', body: JSON.stringify({ name }) });
    if (!response.ok) {
        show($('docErr'), `创建失败：${await response.text()}`);
        return;
    }

    await loadSpaces();
}

async function loadDocuments() {
    if (!state.spaceId) return;

    const response = await api(`/api/spaces/${state.spaceId}/documents?limit=20`);
    if (!response.ok) return;

    const documents = await response.json();
    const list = $('docs');
    list.replaceChildren();

    if (documents.length === 0) {
        list.appendChild(emptyItem('还没有文档'));
        return;
    }

    for (const doc of documents) {
        const item = document.createElement('li');
        const name = document.createElement('span');
        // Document names come from uploads, so they are text, never markup.
        name.textContent = doc.name;
        name.title = doc.error || '';

        const status = document.createElement('span');
        const statusText = doc.status === 'ready' ? 'ready' : doc.status;
        status.className = `pill ${statusText}`;
        status.textContent = statusText;

        item.append(name, status);
        list.appendChild(item);
    }
}

async function upload() {
    const file = $('file').files[0];
    if (!file || !state.spaceId) return;

    const form = new FormData();
    form.append('file', file);
    if ($('acl').value.trim()) form.append('acl', $('acl').value.trim());

    const response = await fetch(`/api/spaces/${state.spaceId}/documents`, {
        method: 'POST',
        headers: state.token ? { Authorization: `Bearer ${state.token}` } : {},
        body: form,
    });

    if (!response.ok) {
        show($('docErr'), `上传失败：${await response.text()}`);
        return;
    }

    const { jobId } = await response.json();
    show($('docErr'), '已排队，解析中…');
    await watchJob(jobId);
    show($('docErr'), '');
    await loadDocuments();
}

async function watchJob(jobId) {
    for (let attempt = 0; attempt < 120; attempt++) {
        await new Promise((resolve) => setTimeout(resolve, 2000));

        const response = await api(`/api/jobs/${jobId}`);
        if (!response.ok) return;

        const job = await response.json();
        if (job.status === 'done' || job.status === 'failed') {
            show($('docErr'), job.status === 'failed' ? `失败：${job.error}` : '');
            return;
        }
    }
}

async function reindex() {
    const response = await api(`/api/spaces/${state.spaceId}/reindex`, { method: 'POST', body: '{}' });
    if (response.ok) {
        show($('docErr'), '重建已排队');
        const { jobId } = await response.json();
        await watchJob(jobId);
        await loadDocuments();
    }
}

async function search() {
    const query = $('q').value.trim();
    if (!query || !state.spaceId) return;

    const response = await api(`/api/spaces/${state.spaceId}/search`, {
        method: 'POST',
        body: JSON.stringify({ query, topK: 5 }),
    });

    const container = $('hits');
    container.replaceChildren();

    if (!response.ok) {
        const error = document.createElement('div');
        error.className = 'err';
        error.textContent = await response.text();
        container.appendChild(error);
        return;
    }

    const result = await response.json();
    if (result.hits.length === 0) {
        container.appendChild(emptyItem('没有命中（也可能是 ACL 过滤掉了）'));
        return;
    }

    result.hits.forEach((hit, index) => {
        const div = document.createElement('div');
        div.className = 'hit';

        const title = document.createElement('b');
        title.textContent = `${index + 1}. p${hit.page ?? '?'}`;

        const rerank = hit.rerankScore === null ? '' : ` rerank=${hit.rerankScore.toFixed(2)}`;
        const score = document.createElement('span');
        score.className = 'score';
        score.textContent = `fusion=${hit.fusionScore.toFixed(3)}${rerank} 源=${hit.listCount}`;

        const body = document.createElement('div');
        body.textContent = hit.text.slice(0, 220);

        div.append(title, score, body);
        container.appendChild(div);
    });
}

function appendMessage(role, text) {
    const div = document.createElement('div');
    div.className = `msg ${role}`;
    div.textContent = text;
    $('chatLog').appendChild(div);
    $('chatLog').scrollTop = $('chatLog').scrollHeight;
    return div;
}

function appendCitations(bubble, citations, conversationId) {
    if (!citations?.length) return;

    const row = document.createElement('div');
    row.className = 'cites';
    for (const citation of citations) {
        const chip = document.createElement('span');
        chip.className = 'cite';
        chip.textContent = `[${citation.index}] ${citation.documentName} p.${citation.page ?? '?'}`;
        chip.title = citation.context || '';
        row.appendChild(chip);
    }
    bubble.appendChild(row);

    if (conversationId) {
        state.conversationId = conversationId;
        $('conv').textContent = `会话 ${conversationId.slice(0, 8)}`;
    }
}

async function ask() {
    const question = $('question').value.trim();
    if (!question || !state.spaceId || state.busy) return;

    state.busy = true;
    $('ask').disabled = true;
    show($('chatErr'), '');
    appendMessage('user', question);
    $('question').value = '';

    const bubble = appendMessage('bot', '');

    try {
        if ($('stream').checked) {
            await askStreaming(question, bubble);
        } else {
            const response = await api(`/api/spaces/${state.spaceId}/chat`, {
                method: 'POST',
                body: JSON.stringify({ query: question, conversationId: state.conversationId }),
            });

            if (!response.ok) throw new Error(await response.text());
            const answer = await response.json();
            bubble.textContent = answer.answer;
            appendCitations(bubble, answer.citations, answer.conversationId);
        }
    } catch (error) {
        bubble.textContent = '出错了';
        show($('chatErr'), String(error));
    } finally {
        state.busy = false;
        $('ask').disabled = false;
    }
}

// EventSource cannot send an Authorization header, so the SSE body is read from fetch directly.
async function askStreaming(question, bubble) {
    const response = await api(`/api/spaces/${state.spaceId}/chat`, {
        method: 'POST',
        body: JSON.stringify({ query: question, stream: true, conversationId: state.conversationId }),
    });

    if (!response.ok || !response.body) throw new Error(await response.text());

    const reader = response.body.getReader();
    const decoder = new TextDecoder();
    let buffer = '';
    let text = '';

    for (;;) {
        const { value, done } = await reader.read();
        if (done) break;

        buffer += decoder.decode(value, { stream: true });
        const frames = buffer.split('\n\n');
        buffer = frames.pop() ?? '';

        for (const frame of frames) {
            const line = frame.split('\n').find((l) => l.startsWith('data: '));
            if (!line) continue;

            const event = JSON.parse(line.slice(6));
            if (event.type === 'delta') {
                text += event.text ?? '';
                bubble.textContent = text;
                $('chatLog').scrollTop = $('chatLog').scrollHeight;
            } else if (event.type === 'done') {
                bubble.textContent = event.final.answer;
                appendCitations(bubble, event.final.citations, event.final.conversationId);
            }
        }
    }
}

$('login').onclick = login;
$('newSpace').onclick = createSpace;
$('upload').onclick = upload;
$('reindex').onclick = reindex;
$('search').onclick = search;
$('ask').onclick = ask;
$('newChat').onclick = () => {
    state.conversationId = null;
    $('chatLog').replaceChildren();
    $('conv').textContent = '';
};
$('space').onchange = async (event) => {
    state.spaceId = event.target.value || null;
    state.conversationId = null;
    $('chatLog').replaceChildren();
    await loadDocuments();
};
$('question').addEventListener('keydown', (event) => {
    if (event.key === 'Enter' && (event.ctrlKey || event.metaKey)) ask();
});
$('q').addEventListener('keydown', (event) => {
    if (event.key === 'Enter') search();
});

// The dev token is the only credential flow in P0; reuse it so the console works on reload.
login();
