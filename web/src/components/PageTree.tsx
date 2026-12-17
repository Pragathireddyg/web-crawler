import { useState } from 'react'
import { api, formatRatio, type LinkRow, type PageTreeNode } from '../api'
import { StatusBadge } from './StatusBadge'

export function PageTree({ root, jobId }: { root: PageTreeNode; jobId: string }) {
  return (
    <ul className="tree">
      <TreeNode node={root} jobId={jobId} defaultOpen />
    </ul>
  )
}

function TreeNode({ node, jobId, defaultOpen = false }: { node: PageTreeNode; jobId: string; defaultOpen?: boolean }) {
  const [open, setOpen] = useState(defaultOpen || node.depth < 1)
  const [links, setLinks] = useState<LinkRow[] | null>(null)
  const [linksError, setLinksError] = useState<string | null>(null)
  const [loadingLinks, setLoadingLinks] = useState(false)
  const hasChildren = node.children.length > 0

  const toggleLinks = async () => {
    if (links) {
      setLinks(null)
      return
    }
    setLoadingLinks(true)
    setLinksError(null)
    try {
      setLinks(await api.getLinks(jobId, node.pageId))
    } catch (e) {
      setLinksError((e as Error).message)
    } finally {
      setLoadingLinks(false)
    }
  }

  return (
    <li>
      <div className="tree-row">
        <div className="tree-main">
          <button className="toggle" onClick={() => setOpen(!open)} disabled={!hasChildren} aria-label={open ? 'Collapse' : 'Expand'}>
            {hasChildren ? (open ? '▾' : '▸') : '•'}
          </button>
          <a href={node.url} target="_blank" rel="noreferrer" className="url" title={node.title ? `${node.title}\n${node.url}` : node.url}>
            <UrlText url={node.url} />
          </a>
        </div>
        <div className="tree-meta">
          <span className="ratio" title="Domain Link Ratio (internal / total outgoing links)">
            ratio <strong>{formatRatio(node.domainLinkRatio)}</strong>
          </span>
          <span className="link-count" title="Internal / total outgoing links">
            {node.internalLinks}/{node.outgoingLinks} links
          </span>
          <StatusBadge status={node.status} />
          {node.outgoingLinks > 0 ? (
            <button className="link-button" onClick={toggleLinks} disabled={loadingLinks}>
              {loadingLinks ? 'loading…' : links ? 'hide links' : 'show links'}
            </button>
          ) : (
            <span className="link-slot" aria-hidden="true" />
          )}
        </div>
        {node.error && <span className="error-text">{node.error}</span>}
      </div>
      {linksError && <div className="error-text tree-error">{linksError}</div>}
      {links && (
        <ul className="links">
          {links.map((l) => (
            <li key={l.url}>
              <span className={l.isInternal ? 'tag tag-internal' : 'tag tag-external'}>{l.isInternal ? 'internal' : 'external'}</span>
              <span title={l.url}>{l.url}</span>
            </li>
          ))}
        </ul>
      )}
      {open && hasChildren && (
        <ul>
          {node.children.map((child) => (
            <TreeNode key={child.pageId} node={child} jobId={jobId} />
          ))}
        </ul>
      )}
    </li>
  )
}

/** Renders the origin muted and the path emphasised, so long sibling URLs are easy to scan. */
function UrlText({ url }: { url: string }) {
  try {
    const { origin } = new URL(url)
    if (url.startsWith(origin)) {
      return (
        <>
          <span className="url-host">{origin}</span>
          {url.slice(origin.length)}
        </>
      )
    }
  } catch {
    /* not a parseable URL; fall through */
  }
  return <>{url}</>
}
