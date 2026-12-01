import ReactMarkdown from 'react-markdown'
import remarkGfm from 'remark-gfm'

/**
 * Answers arrive as Markdown: headings, lists, bold, the occasional table. Rendering it as plain
 * text leaves `**前提条件**` on screen, which is why this exists.
 */
export function Markdown({ content }: { content: string }) {
  return (
    <div className="md">
      <ReactMarkdown remarkPlugins={[remarkGfm]}>{content}</ReactMarkdown>
    </div>
  )
}
