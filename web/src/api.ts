export type JobStatus = 'Pending' | 'Running' | 'Completed' | 'Failed' | 'Canceled'
export type PageStatus = 'Queued' | 'Completed' | 'Failed' | 'Skipped'

export const TERMINAL_STATUSES: JobStatus[] = ['Completed', 'Failed', 'Canceled']

export interface JobProgress {
  discovered: number
  queued: number
  completed: number
  failed: number
  skipped: number
  processed: number
}

export interface JobSummary {
  jobId: string
  url: string
  status: JobStatus
  maxDepth: number
  maxPages: number
  createdAt: string
  startedAt: string | null
  completedAt: string | null
  failureReason: string | null
  pageLimitReached: boolean
  progress: JobProgress
}

export interface JobListItem {
  jobId: string
  url: string
  status: JobStatus
  createdAt: string
  startedAt: string | null
  completedAt: string | null
  pagesDiscovered: number
}

export interface PagedResult<T> {
  items: T[]
  page: number
  pageSize: number
  totalCount: number
}

export interface PageTreeNode {
  pageId: number
  url: string
  depth: number
  status: PageStatus
  httpStatus: number | null
  title: string | null
  outgoingLinks: number
  internalLinks: number
  domainLinkRatio: number | null
  error: string | null
  children: PageTreeNode[]
}

export interface LinkRow {
  url: string
  isInternal: boolean
}

export class ApiError extends Error {
  readonly status: number

  constructor(message: string, status: number) {
    super(message)
    this.status = status
  }
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  let response: Response
  try {
    response = await fetch(path, {
      ...init,
      headers: { 'Content-Type': 'application/json', ...init?.headers },
    })
  } catch {
    throw new ApiError('Cannot reach the Crawl API. Is it running?', 0)
  }

  if (!response.ok) {
    let message = `Request failed (${response.status})`
    try {
      const body = await response.json()
      message = body.detail ?? body.title ?? (typeof body === 'string' ? body : message)
    } catch {
      /* non-JSON error body */
    }
    if (response.status === 404) message = 'Not found'
    throw new ApiError(message, response.status)
  }

  return response.status === 204 ? (undefined as T) : ((await response.json()) as T)
}

export const api = {
  createJob: (url: string, maxDepth?: number) =>
    request<{ jobId: string }>('/api/jobs', { method: 'POST', body: JSON.stringify({ url, maxDepth }) }),
  getJob: (jobId: string) => request<JobSummary>(`/api/jobs/${jobId}`),
  getTree: (jobId: string) => request<PageTreeNode>(`/api/jobs/${jobId}/tree`),
  getLinks: (jobId: string, pageId: number) => request<LinkRow[]>(`/api/jobs/${jobId}/pages/${pageId}/links`),
  listJobs: (page: number, pageSize = 20) => request<PagedResult<JobListItem>>(`/api/jobs?page=${page}&pageSize=${pageSize}`),
  cancelJob: (jobId: string) => request<void>(`/api/jobs/${jobId}/cancel`, { method: 'POST' }),
}

export const formatDate = (value: string | null) => (value ? new Date(value).toLocaleString() : '—')

export const formatRatio = (value: number | null) => (value === null ? '—' : value.toFixed(2))
