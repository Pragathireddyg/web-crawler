import { useEffect, useState } from 'react'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { api, formatDate, type JobListItem, type PagedResult } from '../api'
import { StatusBadge } from '../components/StatusBadge'

const PAGE_SIZE = 20

export function History() {
  const navigate = useNavigate()
  const [params, setParams] = useSearchParams()
  const page = Math.max(1, Number(params.get('page') ?? '1') || 1)
  const [data, setData] = useState<PagedResult<JobListItem> | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [loading, setLoading] = useState(true)

  useEffect(() => {
    let active = true
    setLoading(true)
    api
      .listJobs(page, PAGE_SIZE)
      .then((result) => active && (setData(result), setError(null)))
      .catch((e) => active && setError((e as Error).message))
      .finally(() => active && setLoading(false))
    return () => {
      active = false
    }
  }, [page])

  const totalPages = data ? Math.max(1, Math.ceil(data.totalCount / data.pageSize)) : 1

  return (
    <section>
      <header className="page-header">
        <h1>History</h1>
        <p className="subtitle">Every crawl job, newest first. Select a row to open its results.</p>
      </header>
      {error && <div className="alert">Could not load history: {error}</div>}
      {loading && !data && <div className="loading">Loading…</div>}
      {data && data.items.length === 0 && <div className="card empty">No crawl jobs yet.</div>}
      {data && data.items.length > 0 && (
        <div className="card flush">
          <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th>URL</th>
                <th>Status</th>
                <th className="num">Pages</th>
                <th>Created</th>
                <th>Started</th>
                <th>Completed</th>
              </tr>
            </thead>
            <tbody>
              {data.items.map((job) => (
                <tr key={job.jobId} className="clickable" onClick={() => navigate(`/jobs/${job.jobId}`)}>
                  <td className="url" title={job.url}>{job.url}</td>
                  <td><StatusBadge status={job.status} /></td>
                  <td className="num">{job.pagesDiscovered}</td>
                  <td>{formatDate(job.createdAt)}</td>
                  <td>{formatDate(job.startedAt)}</td>
                  <td>{formatDate(job.completedAt)}</td>
                </tr>
              ))}
            </tbody>
          </table>
          </div>
          <div className="pager">
            <button className="secondary" disabled={page <= 1 || loading} onClick={() => setParams({ page: String(page - 1) })}>
              ← Newer
            </button>
            <span className="muted">
              Page {page} of {totalPages} · {data.totalCount} jobs
            </span>
            <button className="secondary" disabled={page >= totalPages || loading} onClick={() => setParams({ page: String(page + 1) })}>
              Older →
            </button>
          </div>
        </div>
      )}
    </section>
  )
}
