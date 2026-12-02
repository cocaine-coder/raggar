import { useEffect, useRef, useState } from 'react'
import { observer } from 'mobx-react-lite'
import {
  ArrowUp,
  Check,
  FileText,
  History,
  Layers,
  Moon,
  Plus,
  RefreshCw,
  Search,
  Sparkles,
  Sun,
  Trash2,
  Upload,
} from 'lucide-react'
import {
  Badge,
  Button,
  Card,
  CardContent,
  CardHeader,
  CardTitle,
  Dialog,
  DialogContent,
  DialogDescription,
  DialogTitle,
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
  Input,
  ScrollArea,
  Skeleton,
  Switch,
  Tabs,
  TabsContent,
  TabsList,
  TabsTrigger,
  Textarea,
  Tooltip,
  TooltipContent,
  TooltipProvider,
  TooltipTrigger,
} from './components/ui'
import type { Accent, ChatMessage, Stores, ThemeMode } from './stores'
import { cn, formatMs, shortId } from './lib/utils'
import { Markdown } from './components/markdown'

const accentSwatches: { value: Accent; label: string; className: string }[] = [
  { value: 'orange', label: '橙', className: 'bg-[oklch(0.7_0.19_48)]' },
  { value: 'amber', label: '琥珀', className: 'bg-[oklch(0.8_0.16_78)]' },
  { value: 'emerald', label: '翡翠', className: 'bg-[oklch(0.72_0.15_162)]' },
  { value: 'violet', label: '紫罗兰', className: 'bg-[oklch(0.66_0.19_295)]' },
]

function Brand() {
  return (
    <div className="flex items-center gap-2.5">
      <div className="grid size-8 place-items-center rounded-lg bg-primary text-primary-foreground shadow-sm">
        <Sparkles className="size-4" />
      </div>
      <div className="leading-tight">
        <div className="text-sm font-semibold tracking-tight">Raggar</div>
        <div className="text-[10px] uppercase tracking-[0.14em] text-muted-foreground">retrieval console</div>
      </div>
    </div>
  )
}

const ThemeMenu = observer(({ stores }: { stores: Stores }) => {
  const { theme } = stores
  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <Button variant="ghost" size="icon" aria-label="外观">
          {theme.mode === 'dark' ? <Moon className="size-4" /> : <Sun className="size-4" />}
        </Button>
      </DropdownMenuTrigger>
      <DropdownMenuContent>
        <DropdownMenuLabel>外观</DropdownMenuLabel>
        {(['dark', 'light'] as ThemeMode[]).map((mode) => (
          <DropdownMenuItem key={mode} onSelect={() => theme.mode !== mode && theme.toggle()}>
            {mode === 'dark' ? <Moon className="size-4" /> : <Sun className="size-4" />}
            <span>{mode === 'dark' ? '深色' : '浅色'}</span>
            {theme.mode === mode && <Check className="ml-auto size-3.5 text-primary" />}
          </DropdownMenuItem>
        ))}
        <DropdownMenuSeparator />
        <DropdownMenuLabel>主题色</DropdownMenuLabel>
        {accentSwatches.map((accent) => (
          <DropdownMenuItem key={accent.value} onSelect={() => theme.setAccent(accent.value)}>
            <span className={cn('size-3.5 rounded-full', accent.className)} />
            <span>{accent.label}</span>
            {theme.accent === accent.value && <Check className="ml-auto size-3.5 text-primary" />}
          </DropdownMenuItem>
        ))}
      </DropdownMenuContent>
    </DropdownMenu>
  )
})

const LoginGate = observer(({ stores }: { stores: Stores }) => {
  const { session, theme, workspace } = stores
  const [busy, setBusy] = useState(false)

  async function submit() {
    setBusy(true)
    await session.login()
    await workspace.refresh()
    setBusy(false)
  }

  return (
    <div className="grid h-full place-items-center p-6">
      <Card className="w-full max-w-sm">
        <CardHeader>
          <div className="mb-3 flex items-center justify-between">
            <Brand />
            <ThemeMenu stores={stores} />
          </div>
          <CardTitle>连接实例</CardTitle>
          <p className="text-xs text-muted-foreground">
            开发环境用 <code className="rounded bg-muted px-1 py-0.5">/api/auth/dev-token</code> 换取令牌。
            主题当前为 {theme.mode === 'dark' ? '深色' : '浅色'} · {theme.accent}
          </p>
        </CardHeader>
        <CardContent className="space-y-3">
          <label className="block space-y-1">
            <span className="text-xs text-muted-foreground">租户</span>
            <Input value={session.tenant} onChange={(event) => (session.tenant = event.target.value)} />
          </label>
          <label className="block space-y-1">
            <span className="text-xs text-muted-foreground">X-Dev-Secret</span>
            <Input
              type="password"
              value={session.secret}
              onChange={(event) => (session.secret = event.target.value)}
              onKeyDown={(event) => event.key === 'Enter' && submit()}
            />
          </label>
          {session.error && <p className="text-xs text-destructive">{session.error}</p>}
          <Button className="w-full" disabled={busy} onClick={submit}>
            {busy ? '连接中…' : '进入'}
          </Button>
        </CardContent>
      </Card>
    </div>
  )
})

const DocumentPanel = observer(({ stores }: { stores: Stores }) => {
  const { workspace } = stores
  const fileRef = useRef<HTMLInputElement>(null)
  const [acl, setAcl] = useState('')
  const [newSpace, setNewSpace] = useState<string | null>(null)

  return (
    <div className="flex h-full flex-col">
      <div className="flex items-center justify-between px-4 py-3">
        <div className="flex items-center gap-2 text-xs font-medium uppercase tracking-wide text-muted-foreground">
          <Layers className="size-3.5" />
          文档
        </div>
        <div className="flex items-center gap-1">
          <Tooltip>
            <TooltipTrigger asChild>
              <Button variant="ghost" size="icon" onClick={() => workspace.reindex()}>
                <RefreshCw className="size-4" />
              </Button>
            </TooltipTrigger>
            <TooltipContent>按当前切片参数重建索引</TooltipContent>
          </Tooltip>
          <Tooltip>
            <TooltipTrigger asChild>
              <Button variant="ghost" size="icon" onClick={() => fileRef.current?.click()}>
                <Upload className="size-4" />
              </Button>
            </TooltipTrigger>
            <TooltipContent>上传文档</TooltipContent>
          </Tooltip>
        </div>
      </div>

      <div className="space-y-2 px-4 pb-3">
        <Input placeholder="acl 标签（可选，逗号分隔）" value={acl} onChange={(event) => setAcl(event.target.value)} />
        <input
          ref={fileRef}
          type="file"
          className="hidden"
          onChange={(event) => {
            const file = event.target.files?.[0]
            if (file) void workspace.upload(file, acl)
            event.target.value = ''
          }}
        />
        {workspace.jobMessage && (
          <div className="flex items-center gap-2 rounded-lg border border-border/70 bg-muted/50 px-2.5 py-1.5 text-[11px] text-muted-foreground">
            {workspace.uploading && <RefreshCw className="size-3 animate-spin" />}
            {workspace.jobMessage}
          </div>
        )}
      </div>

      <ScrollArea className="min-h-0 flex-1 px-2">
        {workspace.loading && workspace.documents.length === 0 && (
          <div className="space-y-2 px-2">
            <Skeleton className="h-9" />
            <Skeleton className="h-9" />
          </div>
        )}

        {!workspace.loading && workspace.documents.length === 0 && (
          <div className="px-3 py-6 text-center text-xs text-muted-foreground">还没有文档，上传一个开始。</div>
        )}

        <ul className="space-y-1 pb-4">
          {workspace.documents.map((document) => (
            <li key={document.id} className="flex items-start gap-2 rounded-lg px-2.5 py-2 hover:bg-accent/50">
              <FileText className="mt-0.5 size-3.5 shrink-0 text-muted-foreground" />
              <div className="min-w-0 flex-1">
                <div className="truncate text-xs" title={document.name}>
                  {document.name}
                </div>
                <div className="mt-1 flex items-center gap-1.5">
                  <Badge variant={document.status === 'ready' ? 'success' : document.status === 'failed' ? 'danger' : 'muted'}>
                    {document.status}
                  </Badge>
                  <span className="text-[10px] text-muted-foreground">v{document.version}</span>
                </div>
                {document.error && <div className="mt-1 text-[10px] text-destructive">{document.error}</div>}
              </div>
            </li>
          ))}
        </ul>
      </ScrollArea>

      <div className="border-t border-border/70 p-3">
        <Dialog open={newSpace !== null} onOpenChange={(open) => !open && setNewSpace(null)}>
          <Button
            variant="outline"
            className="w-full justify-start gap-2 text-xs"
            onClick={() => setNewSpace((current) => (current === null ? '' : null))}
          >
            <Plus className="size-3.5" />
            新建空间
          </Button>
          <DialogContent>
            <DialogTitle>新建知识空间</DialogTitle>
            <DialogDescription>空间是检索、权限与切块参数的单位。</DialogDescription>
            <div className="mt-4 space-y-3">
              <Input
                autoFocus
                placeholder="例如 地质资料"
                value={newSpace ?? ''}
                onChange={(event) => setNewSpace(event.target.value)}
              />
              <div className="flex justify-end gap-2">
                <Button variant="ghost" onClick={() => setNewSpace(null)}>
                  取消
                </Button>
                <Button
                  disabled={!newSpace?.trim()}
                  onClick={async () => {
                    if (newSpace) await workspace.createSpace(newSpace.trim())
                    setNewSpace(null)
                  }}
                >
                  创建
                </Button>
              </div>
            </div>
          </DialogContent>
        </Dialog>
      </div>
    </div>
  )
})

function CitationChips({ message }: { message: ChatMessage }) {
  if (message.citations.length === 0) return null

  return (
    <div className="mt-3 flex flex-wrap gap-1.5">
      {message.citations.map((citation) => (
        <Tooltip key={citation.index}>
          <TooltipTrigger asChild>
            <span className="cursor-default rounded-full border border-border/70 bg-background/40 px-2 py-0.5 text-[10px] text-muted-foreground transition-colors hover:border-primary/50 hover:text-foreground">
              [{citation.index}] p.{citation.page ?? '?'}
            </span>
          </TooltipTrigger>
          <TooltipContent>
            <div className="space-y-1">
              <div className="font-medium">{citation.documentName}</div>
              {citation.context && <div className="text-muted-foreground">{citation.context}</div>}
            </div>
          </TooltipContent>
        </Tooltip>
      ))}
    </div>
  )
}

const ChatPanel = observer(({ stores }: { stores: Stores }) => {
  const { chat, workspace } = stores
  const endRef = useRef<HTMLDivElement>(null)
  const [historyOpen, setHistoryOpen] = useState(false)

  useEffect(() => {
    endRef.current?.scrollIntoView({ behavior: 'smooth', block: 'end' })
  }, [chat.messages.length, chat.messages.at(-1)?.text])

  return (
    <div className="flex h-full min-h-0 flex-col">
      <ScrollArea className="min-h-0 flex-1">
        <div className="mx-auto flex w-full max-w-3xl flex-col gap-5 px-5 py-6">
          {chat.messages.length === 0 && (
            <div className="mt-10 space-y-2 text-center">
              <div className="mx-auto grid size-10 place-items-center rounded-xl bg-primary/15 text-primary">
                <Sparkles className="size-5" />
              </div>
              <div className="text-sm font-medium">就这个空间里的资料提问</div>
              <div className="text-xs text-muted-foreground">
                模型会先查资料再回答，引用编号可对应到页码；资料里没有的会直说。
              </div>
            </div>
          )}

          {chat.messages.map((message) =>
            message.role === 'user' ? (
              <div key={message.id} className="ml-auto max-w-[85%] rounded-2xl rounded-br-md bg-primary/15 px-4 py-2.5 text-sm">
                {message.text}
              </div>
            ) : (
              <div key={message.id} className="max-w-full">
                <div className="mb-1.5 flex items-center gap-2 text-[11px] text-muted-foreground">
                  <span className="grid size-5 place-items-center rounded-md bg-primary/15 text-primary">
                    <Sparkles className="size-3" />
                  </span>
                  Raggar
                  {message.elapsedMs != null && <span className="font-mono">{formatMs(message.elapsedMs)}</span>}
                  {message.answered === false && <Badge variant="muted">拒答</Badge>}
                </div>
                <div
                  className={cn(
                    'rounded-2xl rounded-tl-md border border-border/70 bg-card/70 px-4 py-3 text-sm leading-relaxed',
                    message.streaming && 'streaming-caret',
                  )}
                >
                  {message.text ? <Markdown content={message.text} /> : message.streaming ? null : '…'}
                </div>
                {message.error && <div className="mt-1 text-xs text-destructive">{message.error}</div>}
                <CitationChips message={message} />
              </div>
            ),
          )}
          <div ref={endRef} />
        </div>
      </ScrollArea>

      <div className="border-t border-border/70 bg-card/40 px-5 py-3">
        <div className="mx-auto w-full max-w-3xl space-y-2">
          <div className="relative">
            <Textarea
              rows={2}
              placeholder="问点什么，Ctrl+Enter 发送"
              value={chat.question}
              onChange={(event) => (chat.question = event.target.value)}
              onKeyDown={(event) => {
                if (event.key === 'Enter' && (event.ctrlKey || event.metaKey)) void chat.ask()
              }}
              className="pr-12"
            />
            <Button
              size="icon"
              className="absolute bottom-2 right-2"
              disabled={chat.busy || !chat.question.trim() || !workspace.activeId}
              onClick={() => void chat.ask()}
              aria-label="发送"
            >
              <ArrowUp className="size-4" />
            </Button>
          </div>
          <div className="flex items-center gap-3 text-[11px] text-muted-foreground">
            <label className="flex items-center gap-1.5">
              <Switch checked={chat.stream} onCheckedChange={(checked) => (chat.stream = checked)} />
              流式
            </label>
            <span className="font-mono">{chat.conversationId ? `会话 ${shortId(chat.conversationId)}` : '新会话'}</span>
            <div className="flex-1" />
            <Button
              variant="ghost"
              size="sm"
              onClick={() => {
                setHistoryOpen(true)
                void chat.loadConversations()
              }}
            >
              <History className="size-3.5" />
              历史
            </Button>
            <Button variant="ghost" size="sm" onClick={() => chat.newConversation()}>
              新会话
            </Button>
          </div>
        </div>
      </div>

      <Dialog open={historyOpen} onOpenChange={setHistoryOpen}>
        <DialogContent>
          <DialogTitle>会话历史</DialogTitle>
          <DialogDescription>
            这个空间里的对话，点开继续。历史消息保留正文；引用编号只在产生它的那一轮里显示。
          </DialogDescription>
          <div className="mt-3 max-h-80 space-y-1 overflow-y-auto">
            {chat.historyLoading && <div className="px-2 py-1.5 text-xs text-muted-foreground">加载中…</div>}
            {!chat.historyLoading && chat.conversations.length === 0 && (
              <div className="px-2 py-1.5 text-xs text-muted-foreground">还没有会话。</div>
            )}
            {chat.conversations.map((conversation) => (
              <div
                key={conversation.id}
                className={cn(
                  'group flex items-center gap-2 rounded-lg px-2 py-1.5 hover:bg-accent/50',
                  conversation.id === chat.conversationId && 'bg-primary/10',
                )}
              >
                <button
                  className="min-w-0 flex-1 text-left"
                  onClick={() => {
                    void chat.openConversation(conversation.id)
                    setHistoryOpen(false)
                  }}
                >
                  <div className="truncate text-sm">{conversation.title ?? '未命名会话'}</div>
                  <div className="text-[11px] text-muted-foreground">
                    {conversation.messageCount} 条 · {new Date(conversation.updatedAt).toLocaleString()}
                  </div>
                </button>
                <Button
                  variant="ghost"
                  size="icon"
                  className="size-7 opacity-0 group-hover:opacity-100"
                  aria-label="删除会话"
                  onClick={() => void chat.deleteConversation(conversation.id)}
                >
                  <Trash2 className="size-3.5" />
                </Button>
              </div>
            ))}
          </div>
        </DialogContent>
      </Dialog>
    </div>
  )
})

const SearchPanel = observer(({ stores }: { stores: Stores }) => {
  const { search } = stores

  return (
    <div className="flex h-full min-h-0 flex-col">
      <div className="border-b border-border/70 px-5 py-3">
        <div className="mx-auto flex w-full max-w-3xl items-center gap-2">
          <div className="relative flex-1">
            <Search className="pointer-events-none absolute left-2.5 top-1/2 size-3.5 -translate-y-1/2 text-muted-foreground" />
            <Input
              className="pl-8"
              placeholder="关键词，例如 BIOS 烧录"
              value={search.query}
              onChange={(event) => (search.query = event.target.value)}
              onKeyDown={(event) => event.key === 'Enter' && void search.run()}
            />
          </div>
          <Button disabled={search.loading} onClick={() => void search.run()}>
            {search.loading ? '检索中' : '检索'}
          </Button>
        </div>
      </div>

      <ScrollArea className="min-h-0 flex-1">
        <div className="mx-auto w-full max-w-3xl space-y-2 px-5 py-4">
          {search.error && <div className="text-xs text-destructive">{search.error}</div>}

          {!search.error && search.hits.length === 0 && !search.loading && (
            <div className="py-10 text-center text-xs text-muted-foreground">
              输入关键词检索；看不到结果也可能是 ACL 过滤掉了。
            </div>
          )}

          {search.hits.map((hit, index) => (
            <Card key={hit.chunkId} className="transition-colors hover:border-primary/40">
              <CardContent className="space-y-2 p-4">
                <div className="flex items-center gap-2 text-[11px] text-muted-foreground">
                  <span className="font-mono text-foreground">{index + 1}</span>
                  <Badge variant="muted">p.{hit.page ?? '?'}</Badge>
                  <Badge variant={hit.kind === 'table' ? 'default' : 'muted'}>{hit.kind}</Badge>
                  <span className="font-mono">fusion {hit.fusionScore.toFixed(3)}</span>
                  {hit.rerankScore != null && (
                    <span className={cn('font-mono', hit.rerankScore >= 0 ? 'text-primary' : 'text-muted-foreground')}>
                      rerank {hit.rerankScore.toFixed(2)}
                    </span>
                  )}
                  <span className="ml-auto">{hit.listCount} 路命中</span>
                </div>
                {hit.context && <div className="text-[11px] text-muted-foreground">{hit.context}</div>}
                <div className="whitespace-pre-wrap text-xs leading-relaxed">{hit.text.slice(0, 400)}</div>
              </CardContent>
            </Card>
          ))}
        </div>
      </ScrollArea>
    </div>
  )
})

const SpaceSwitcher = observer(({ stores }: { stores: Stores }) => {
  const { workspace } = stores
  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <Button variant="outline" size="sm" className="gap-2">
          <Layers className="size-3.5" />
          {workspace.active?.name ?? '选择空间'}
        </Button>
      </DropdownMenuTrigger>
      <DropdownMenuContent align="start">
        <DropdownMenuLabel>知识空间</DropdownMenuLabel>
        {workspace.spaces.map((space) => (
          <DropdownMenuItem key={space.id} onSelect={() => void workspace.select(space.id)}>
            <span className="truncate">{space.name}</span>
            {workspace.activeId === space.id && <Check className="ml-auto size-3.5 text-primary" />}
          </DropdownMenuItem>
        ))}
        {workspace.spaces.length === 0 && <DropdownMenuItem disabled>还没有空间</DropdownMenuItem>}
      </DropdownMenuContent>
    </DropdownMenu>
  )
})

const Shell = observer(({ stores }: { stores: Stores }) => {
  const { session, workspace, chat } = stores

  useEffect(() => {
    if (session.signedIn) void workspace.refresh()
  }, [session.signedIn, workspace])

  if (!session.signedIn) return <LoginGate stores={stores} />

  return (
    <div className="flex h-full flex-col bg-background">
      <header className="glass sticky top-0 z-20 flex h-14 items-center gap-3 border-b border-border/70 px-4">
        <Brand />
        <div className="mx-2 h-6 w-px bg-border/70" />
        <SpaceSwitcher stores={stores} />
        <div className="flex-1" />
        {workspace.active && (
          <div className="hidden items-center gap-2 text-[11px] text-muted-foreground md:flex">
            <Badge variant="muted">{workspace.active.embeddingModel}</Badge>
            <span className="font-mono">{workspace.active.dimensions}d</span>
            <span className="font-mono">
              {workspace.active.maxTokens}/{workspace.active.overlapTokens}
            </span>
          </div>
        )}
        <ThemeMenu stores={stores} />
      </header>

      <div className="flex min-h-0 flex-1">
        <aside className="hidden w-[320px] shrink-0 border-r border-border/70 bg-card/30 md:block">
          <DocumentPanel stores={stores} />
        </aside>

        <main className="flex min-w-0 flex-1 flex-col">
          <Tabs defaultValue="chat" className="flex h-full min-h-0 flex-col">
            <div className="flex items-center gap-3 border-b border-border/70 px-4 py-2">
              <TabsList>
                <TabsTrigger value="chat">
                  <Sparkles className="size-3.5" />
                  问答
                </TabsTrigger>
                <TabsTrigger value="search">
                  <Search className="size-3.5" />
                  检索
                </TabsTrigger>
              </TabsList>
              <div className="flex-1" />
              <span className="font-mono text-[11px] text-muted-foreground">
                {workspace.documents.length} docs
              </span>
            </div>
            <TabsContent value="chat" className="min-h-0 flex-1">
              <ChatPanel stores={stores} />
            </TabsContent>
            <TabsContent value="search" className="min-h-0 flex-1">
              <SearchPanel stores={stores} />
            </TabsContent>
          </Tabs>
        </main>
      </div>

      {chat.error && (
        <div className="border-t border-destructive/40 bg-destructive/10 px-4 py-2 text-xs text-destructive">
          {chat.error}
        </div>
      )}
    </div>
  )
})

export function App({ stores }: { stores: Stores }) {
  return (
    <TooltipProvider delayDuration={200}>
      <Shell stores={stores} />
    </TooltipProvider>
  )
}