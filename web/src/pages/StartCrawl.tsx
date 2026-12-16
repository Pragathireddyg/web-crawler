import { useState, type FormEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import { api } from '../api'

/** Reserved host served from files bundled with the worker; it still goes through the API, queue, worker and DB. */
export const SAMPLE_SITE_URL = 'https://sample.crawler.test/'

export function StartCrawl() {
  const navigate = useNavigate()
  const [url, setUrl] = useState('')
  const [maxDepth, setMaxDepth] = useState('2')
  const [submitting, setSubmitting] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setSubmitting(true)
    setError(null)
    try {
      const { jobId } = await api.createJob(url.trim(), maxDepth === '' ? undefined : Number(maxDepth))
      navigate(`/jobs/${jobId}`)
    } catch (err) {
      setError((err as Error).message)
      setSubmitting(false)
    }
  }

  return (
    <section>
      <header className="page-header">
        <h1>Start a crawl</h1>
        <p className="subtitle">Enter a website and the crawler will follow its internal links up to the chosen depth.</p>
      </header>
      <form onSubmit={submit} className="card form">
        <label>
          Website URL
          <input type="text" required placeholder="https://example.com" value={url} onChange={(e) => setUrl(e.target.value)} autoFocus />
        </label>
        <div className="field-hint">
          No site in mind?{' '}
          <button type="button" className="link-button" onClick={() => setUrl(SAMPLE_SITE_URL)}>
            Use sample site
          </button>{' '}
          (8 bundled pages, works offline)
        </div>
        <label>
          Max depth <span className="muted">(0–5, default 2)</span>
          <input type="number" min={0} max={5} value={maxDepth} onChange={(e) => setMaxDepth(e.target.value)} />
        </label>
        {error && <div className="alert">{error}</div>}
        <button type="submit" disabled={submitting || url.trim() === ''}>
          {submitting ? 'Starting…' : 'Start Crawl'}
        </button>
      </form>
    </section>
  )
}
