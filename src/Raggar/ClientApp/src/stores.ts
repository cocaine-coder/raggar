import { makeAutoObservable, runInAction } from 'mobx'

// ---- types mirroring the API ----------------------------------------------------------------

export type Space = {
  id: string
  name: string
  embeddingModel: string
  dimensions: number
  maxTokens: number
  overlapTokens: number
  topK: number
  rerankCap: number
}

export type RaggarDocument = {
  id: string
  name: string
  status: string
  version: number
  error: string | null
  createdAt: string
}

export type SearchHit = {
  chunkId: string
  documentId: string
  documentName: string
  page: number | null
  kind: string
  context: string | null
  text: string
  fusionScore: number
  rerankScore: number | null
  sourceScore: number | null
  listCount: number
}

export type Citation = {
  index: number
  chunkId: string
  documentId: string
  documentName: string
  page: number | null
  context: string | null
}

export type ChatAnswer = {
  answer: string
  citations: Citation[]
  conversationId: string
  queryLogId: string
  answered: boolean
  degraded: boolean
  elapsedMilliseconds: number
}

export type ChatMessage = {
  id: string
  role: 'user' | 'assistant'
  text: string
  citations: Citation[]
  answered?: boolean
  elapsedMs?: number
  streaming?: boolean
  error?: string
}

// ---- persistence ---------------------------------------------------------------------------

const storage = {
  get(key: string): string | null {
    try {
      return localStorage.getItem(key)
    } catch {
      return null
    }
  },
  set(key: string, value: string) {
    try {
      localStorage.setItem(key, value)
    } catch {
      /* private mode */
    }
  },
}

export type ThemeMode = 'light' | 'dark'
export type Accent = 'orange' | 'amber' | 'emerald' | 'violet'

/**
 * Theme lives on <html> as a class plus a data attribute, so CSS owns the palette and React only
 * flips two switches.
 */
export class ThemeStore {
  mode: ThemeMode = (storage.get('raggar.theme') as ThemeMode) ?? 'dark'
  accent: Accent = (storage.get('raggar.accent') as Accent) ?? 'orange'

  constructor() {
    makeAutoObservable(this)
    this.apply()
  }

  toggle() {
    this.mode = this.mode === 'dark' ? 'light' : 'dark'
    this.apply()
  }

  setAccent(accent: Accent) {
    this.accent = accent
    this.apply()
  }

  private apply() {
    const root = document.documentElement
    root.classList.toggle('dark', this.mode === 'dark')
    root.dataset.accent = this.accent
    storage.set('raggar.theme', this.mode)
    storage.set('raggar.accent', this.accent)
  }
}

// ---- session -------------------------------------------------------------------------------

export class SessionStore {
  token: string | null = null
  tenant = storage.get('raggar.tenant') ?? 'dev'
  secret = 'local-dev-secret'
  error: string | null = null
  loading = false

  constructor() {
    makeAutoObservable(this)
  }

  get signedIn() {
    return this.token !== null
  }

  async login() {
    this.loading = true
    this.error = null
    try {
      const response = await fetch('/api/auth/dev-token', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-Dev-Secret': this.secret },
        body: JSON.stringify({ tenantId: this.tenant }),
      })

      if (!response.ok) {
        throw new Error(response.status === 401 ? '密钥不正确' : `登录失败 (${response.status})`)
      }

      const body = (await response.json()) as { accessToken: string }
      runInAction(() => {
        this.token = body.accessToken
        storage.set('raggar.tenant', this.tenant)
      })
    } catch (error) {
      runInAction(() => {
        this.error = error instanceof Error ? error.message : String(error)
      })
    } finally {
      runInAction(() => {
        this.loading = false
      })
    }
  }

  /** Authenticated fetch; a 401 clears the token so the UI can ask again. */
  async api(path: string, init: RequestInit = {}) {
    const headers = new Headers(init.headers)
    headers.set('Content-Type', 'application/json')
    if (this.token) headers.set('Authorization', `Bearer ${this.token}`)

    const response = await fetch(path, { ...init, headers })
    if (response.status === 401) {
      runInAction(() => {
        this.token = null
      })
    }
    return response
  }
}

// ---- workspaces ----------------------------------------------------------------------------

export class WorkspaceStore {
  spaces: Space[] = []
  activeId: string | null = null
  documents: RaggarDocument[] = []
  loading = false
  uploading = false
  jobMessage: string | null = null
  error: string | null = null

  constructor(private readonly session: SessionStore) {
    makeAutoObservable(this, {}, { autoBind: true })
  }

  get active(): Space | null {
    return this.spaces.find((space) => space.id === this.activeId) ?? null
  }

  async refresh() {
    if (!this.session.signedIn) return
    this.loading = true
    try {
      const response = await this.session.api('/api/spaces')
      if (!response.ok) throw new Error(await response.text())

      const spaces = (await response.json()) as Space[]
      runInAction(() => {
        this.spaces = spaces
        if (!this.activeId || !spaces.some((space) => space.id === this.activeId)) {
          this.activeId = spaces[0]?.id ?? null
        }
      })
      await this.loadDocuments()
    } catch (error) {
      runInAction(() => {
        this.error = error instanceof Error ? error.message : String(error)
      })
    } finally {
      runInAction(() => {
        this.loading = false
      })
    }
  }

  async select(spaceId: string) {
    this.activeId = spaceId
    await this.loadDocuments()
  }

  async loadDocuments() {
    if (!this.activeId) {
      this.documents = []
      return
    }

    const response = await this.session.api(`/api/spaces/${this.activeId}/documents?limit=50`)
    if (!response.ok) return

    const documents = (await response.json()) as RaggarDocument[]
    runInAction(() => {
      this.documents = documents
    })
  }

  async createSpace(name: string) {
    const response = await this.session.api('/api/spaces', {
      method: 'POST',
      body: JSON.stringify({ name }),
    })

    if (!response.ok) {
      this.error = await response.text()
      return
    }

    await this.refresh()
  }

  async upload(file: File, acl: string) {
    if (!this.activeId) return
    this.uploading = true
    this.jobMessage = '上传中…'

    try {
      const form = new FormData()
      form.append('file', file)
      if (acl.trim()) form.append('acl', acl.trim())

      const headers = new Headers()
      if (this.session.token) headers.set('Authorization', `Bearer ${this.session.token}`)

      const response = await fetch(`/api/spaces/${this.activeId}/documents`, {
        method: 'POST',
        headers,
        body: form,
      })

      if (!response.ok) throw new Error(await response.text())

      const { jobId } = (await response.json()) as { jobId: string }
      await this.watchJob(jobId)
      await this.loadDocuments()
    } catch (error) {
      runInAction(() => {
        this.jobMessage = error instanceof Error ? error.message : String(error)
      })
    } finally {
      runInAction(() => {
        this.uploading = false
      })
    }
  }

  async reindex() {
    if (!this.activeId) return
    const response = await this.session.api(`/api/spaces/${this.activeId}/reindex`, {
      method: 'POST',
      body: '{}',
    })

    if (!response.ok) {
      this.jobMessage = await response.text()
      return
    }

    const { jobId } = (await response.json()) as { jobId: string }
    await this.watchJob(jobId)
    await this.loadDocuments()
  }

  /** Polls a job, reporting progress in the panel instead of blocking the UI. */
  private async watchJob(jobId: string) {
    for (let attempt = 0; attempt < 150; attempt++) {
      await new Promise((resolve) => setTimeout(resolve, 2000))

      const response = await this.session.api(`/api/jobs/${jobId}`)
      if (!response.ok) break

      const job = (await response.json()) as { status: string; attempts: number; error: string | null }
      runInAction(() => {
        this.jobMessage =
          job.status === 'queued'
            ? `排队中（第 ${job.attempts} 次）`
            : job.status === 'running'
              ? '解析 / 向量化中…'
              : job.status === 'failed'
                ? `失败：${job.error ?? '未知错误'}`
                : '完成'
      })

      if (job.status === 'done' || job.status === 'failed') {
        await this.loadDocuments()
        setTimeout(
          () =>
            runInAction(() => {
              this.jobMessage = null
            }),
          4000,
        )
        return
      }
    }
  }
}

// ---- search --------------------------------------------------------------------------------

export class SearchStore {
  query = ''
  hits: SearchHit[] = []
  loading = false
  error: string | null = null
  elapsedMs: number | null = null

  constructor(
    private readonly session: SessionStore,
    private readonly workspace: WorkspaceStore,
  ) {
    makeAutoObservable(this, {}, { autoBind: true })
  }

  async run() {
    if (!this.query.trim() || !this.workspace.activeId) return
    this.loading = true
    this.error = null

    try {
      const response = await this.session.api(`/api/spaces/${this.workspace.activeId}/search`, {
        method: 'POST',
        body: JSON.stringify({ query: this.query, topK: 8 }),
      })

      if (!response.ok) throw new Error(await response.text())

      const body = (await response.json()) as { hits: SearchHit[]; elapsedMilliseconds: number }
      runInAction(() => {
        this.hits = body.hits
        this.elapsedMs = body.elapsedMilliseconds
      })
    } catch (error) {
      runInAction(() => {
        this.error = error instanceof Error ? error.message : String(error)
      })
    } finally {
      runInAction(() => {
        this.loading = false
      })
    }
  }
}

// ---- chat ----------------------------------------------------------------------------------

export class ChatStore {
  messages: ChatMessage[] = []
  question = ''
  conversationId: string | null = null
  busy = false
  stream = true
  error: string | null = null

  constructor(
    private readonly session: SessionStore,
    private readonly workspace: WorkspaceStore,
  ) {
    makeAutoObservable(this, {}, { autoBind: true })
  }

  reset() {
    this.messages = []
    this.conversationId = null
    this.error = null
  }

  async ask() {
    const question = this.question.trim()
    if (!question || !this.workspace.activeId || this.busy) return

    this.busy = true
    this.error = null
    this.question = ''

    const user: ChatMessage = { id: crypto.randomUUID(), role: 'user', text: question, citations: [] }
    this.messages.push(user, {
      id: crypto.randomUUID(),
      role: 'assistant',
      text: '',
      citations: [],
      streaming: true,
    })

    // Read the message back out of the array: MobX stores an observable proxy, and mutating the
    // literal that was pushed would update a detached object and never re-render.
    const assistant = this.messages.at(-1)
    if (!assistant) throw new Error('assistant message was not appended')

    try {
      if (this.stream) {
        await this.askStreaming(question, assistant)
      } else {
        await this.askOnce(question, assistant)
      }
    } catch (error) {
      runInAction(() => {
        assistant.streaming = false
        assistant.error = error instanceof Error ? error.message : String(error)
      })
    } finally {
      runInAction(() => {
        this.busy = false
        assistant.streaming = false
      })
    }
  }

  private async askOnce(question: string, assistant: ChatMessage) {
    const response = await this.session.api(`/api/spaces/${this.workspace.activeId}/chat`, {
      method: 'POST',
      body: JSON.stringify({ query: question, conversationId: this.conversationId }),
    })

    if (!response.ok) throw new Error(await response.text())

    const answer = (await response.json()) as ChatAnswer
    runInAction(() => {
      assistant.text = answer.answer
      assistant.citations = answer.citations
      assistant.answered = answer.answered
      assistant.elapsedMs = answer.elapsedMilliseconds
      this.conversationId = answer.conversationId
    })
  }

  /**
   * Reads the SSE body from fetch: EventSource cannot send an Authorization header, and the
   * conversation id has to travel with the request.
   */
  private async askStreaming(question: string, assistant: ChatMessage) {
    const response = await this.session.api(`/api/spaces/${this.workspace.activeId}/chat`, {
      method: 'POST',
      body: JSON.stringify({ query: question, stream: true, conversationId: this.conversationId }),
    })

    if (!response.ok || !response.body) throw new Error(await response.text())

    const reader = response.body.getReader()
    const decoder = new TextDecoder()
    let buffer = ''

    for (;;) {
      const { value, done } = await reader.read()
      if (done) break

      buffer += decoder.decode(value, { stream: true })
      const frames = buffer.split('\n\n')
      buffer = frames.pop() ?? ''

      for (const frame of frames) {
        const line = frame.split('\n').find((candidate) => candidate.startsWith('data: '))
        if (!line) continue

        const event = JSON.parse(line.slice(6)) as {
          type: string
          text?: string | null
          final?: ChatAnswer
        }

        runInAction(() => {
          if (event.type === 'delta' && event.text) {
            assistant.text += event.text
          } else if (event.type === 'done' && event.final) {
            assistant.text = event.final.answer
            assistant.citations = event.final.citations
            assistant.answered = event.final.answered
            assistant.elapsedMs = event.final.elapsedMilliseconds
            this.conversationId = event.final.conversationId
          }
        })
      }
    }
  }
}

export type Stores = {
  theme: ThemeStore
  session: SessionStore
  workspace: WorkspaceStore
  search: SearchStore
  chat: ChatStore
}

export function createStores(): Stores {
  const theme = new ThemeStore()
  const session = new SessionStore()
  const workspace = new WorkspaceStore(session)
  return {
    theme,
    session,
    workspace,
    search: new SearchStore(session, workspace),
    chat: new ChatStore(session, workspace),
  }
}