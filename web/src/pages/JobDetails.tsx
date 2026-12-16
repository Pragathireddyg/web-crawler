import { useEffect, useState } from 'react'
import { Link, useParams } from 'react-router-dom'
import { api, formatDate, TERMINAL_STATUSES, type JobSummary, type PageTreeNode } from '../api'
import { PageTree } from '../components/PageTree'
import { StatusBadge } from '../components/StatusBadge'

const POLL_INTERVAL_MS = 1500

export function JobDetails() {
  const { jobId = '' } = useParams()
  const [job, setJob] = useState<JobSummary | null>(null)
  const [tree, setTree] = useState<PageTreeNode | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [treeError, setTreeError] = useState<string | null>(null)
  const [canceling, setCanceling] = useState(false)

  // Poll the job summary until it reaches a terminal state.
  useEffect(() => {
    let active = true
    let timer: number | undefined

    const poll = async () => {
      try {
        const summary = await api.getJob(jobId)
        if (!active) return
        setJob(summary)
        setError(null)
        if (!TERMINAL_STATUSES.includes(summary.status)) timer = window.setTimeout(poll, POLL_INTERVAL_MS)
      } catch (e) {
        if (!active) return
        setError((e as Error).message)
        // Keep retrying transient errors; stop on 404.
        if ((e as { status?: number }).status !== 404) timer = window.setTimeout(poll, POLL_INTERVAL_MS * 2)
      }
    }

    setJob(null)
    setTree(null)
    poll()
    return () => {
      active = false
      window.clearTimeout(timer)
    }
  }, [jobId])

  const isTerminal = job !== null && TERMINAL_STATUSES.includes(job.status)

  useEffect(() => {
    if (!isTerminal) return
    api.getTree(jobId).then(setTree).catch((e) => setTreeError((e as Error).message))
  }, [isTerminal, jobId])

  const cancel = async () => {
    setCanceling(true)
    try {
      await api.cancelJob(jobId)
      setJob(await api.getJob(jobId))
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setCanceling(false)
    }
  }

  if (!job) {
    return error ? <div className="alert">Could not load job: {error}</div> : <div className="loading">Loading job…</div>
  }

  const { progress } = job
  const percent = progress.discovered === 0 ? 0 : Math.round((progress.processed / progress.discovered) * 100)

  const stats = [
    { key: 'discovered', label: 'Discovered', value: progress.discovered },
    { key: 'ok', label: 'OK', value: progress.completed },
    { key: 'failed', label: 'Failed', value: progress.failed },
    { key: 'skipped', label: 'Non-HTML', value: progress.skipped },
    { key: 'queued', label: 'Queued', value: progress.queued },
  ]

  return (
    <section>
      <header className="page-header">
        <Link to="/history" className="eyebrow">← All jobs</Link>
        <h1>
          Job details <StatusBadge status={job.status} />
        </h1>
        <p className="subtitle">
          <a href={job.url} target="_blank" rel="noreferrer">{job.url}</a>
        </p>
      </header>
      {error && <div className="alert">Connection problem, retrying… ({error})</div>}

      <div className="job-grid">
        <div className="card">
          <div className="card-header"><h2>Overview</h2></div>
          <dl className="details">
            <dt>Job ID</dt>
            <dd><code>{job.jobId}</code></dd>
            <dt>URL</dt>
            <dd><a href={job.url} target="_blank" rel="noreferrer">{job.url}</a></dd>
            <dt>Max depth / pages</dt>
            <dd>{job.maxDepth} / {job.maxPages}</dd>
            <dt>Created</dt>
            <dd>{formatDate(job.createdAt)}</dd>
            <dt>Started</dt>
            <dd>{formatDate(job.startedAt)}</dd>
            <dt>Completed</dt>
            <dd>{formatDate(job.completedAt)}</dd>
            {job.failureReason && (
              <>
                <dt>Failure reason</dt>
                <dd className="error-text">{job.failureReason}</dd>
              </>
            )}
          </dl>
        </div>

        <div className="card progress-block">
          <div className="card-header"><h2>Progress</h2></div>
          <div className="progress-head">
            <span className="muted">
              {progress.processed} of {progress.discovered} pages processed
            </span>
            <strong>{isTerminal ? 100 : percent}%</strong>
          </div>
          <div className="progress" role="progressbar" aria-valuenow={percent} aria-valuemin={0} aria-valuemax={100}>
            <div className={`progress-bar ${isTerminal ? '' : 'animated'}`} style={{ width: `${isTerminal ? 100 : percent}%` }} />
          </div>
          <div className="stats">
            {stats.map((s) => (
              <div key={s.key} className={`stat ${s.key}${s.value === 0 && s.key !== 'discovered' ? ' zero' : ''}`}>
                <span className="stat-value">{s.value}</span>
                <span className="stat-label">{s.label}</span>
              </div>
            ))}
          </div>
          {job.pageLimitReached && <div className="note">The max pages limit ({job.maxPages}) was reached; some links were not followed.</div>}

          {!isTerminal && (
            <div className="actions">
              <button className="secondary danger" onClick={cancel} disabled={canceling}>
                {canceling ? 'Canceling…' : 'Cancel job'}
              </button>
            </div>
          )}
        </div>
      </div>

      {isTerminal && (
        <div className="card">
          <div className="card-header">
            <h2>Discovered pages</h2>
            <span className="hint">Ratio = internal ÷ total outgoing links</span>
          </div>
          {treeError && <div className="alert">Could not load results: {treeError}</div>}
          {!tree && !treeError && <div className="loading">Loading results…</div>}
          {tree && <PageTree root={tree} jobId={jobId} />}
        </div>
      )}
    </section>
  )
}
