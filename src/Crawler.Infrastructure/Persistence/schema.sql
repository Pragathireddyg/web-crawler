-- Idempotent schema (applied at startup under an advisory lock by API and Worker).
-- Status columns are smallint enums: see Crawler.Domain.JobStatus / PageStatus.

CREATE TABLE IF NOT EXISTS crawl_jobs (
    id                  uuid        PRIMARY KEY,
    url                 text        NOT NULL,
    starting_host       text        NOT NULL,
    max_depth           int         NOT NULL,
    max_pages           int         NOT NULL,
    status              smallint    NOT NULL,
    failure_reason      text        NULL,
    page_limit_reached  boolean     NOT NULL DEFAULT false,
    created_at          timestamptz NOT NULL,
    started_at          timestamptz NULL,
    completed_at        timestamptz NULL
);

-- Outbox: a Pending job whose published_at is NULL has not been confirmed by the broker yet.
ALTER TABLE crawl_jobs ADD COLUMN IF NOT EXISTS published_at   timestamptz NULL;
ALTER TABLE crawl_jobs ADD COLUMN IF NOT EXISTS correlation_id text        NULL;
CREATE INDEX IF NOT EXISTS ix_crawl_jobs_unpublished ON crawl_jobs (created_at) WHERE published_at IS NULL AND status = 0;

-- History screen: most recent first.
CREATE INDEX IF NOT EXISTS ix_crawl_jobs_created_at ON crawl_jobs (created_at DESC, id DESC);

CREATE TABLE IF NOT EXISTS crawl_pages (
    id                 bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    job_id             uuid        NOT NULL REFERENCES crawl_jobs (id) ON DELETE CASCADE,
    url                text        NOT NULL,           -- normalised absolute URL (max 2048 chars)
    depth              int         NOT NULL,
    parent_page_id     bigint      NULL REFERENCES crawl_pages (id) ON DELETE CASCADE, -- page that discovered it first
    status             smallint    NOT NULL,
    http_status        int         NULL,
    content_type       text        NULL,
    title              text        NULL,
    outgoing_links     int         NOT NULL DEFAULT 0,
    internal_links     int         NOT NULL DEFAULT 0,
    domain_link_ratio  numeric(5,4) NULL,
    error              text        NULL,
    discovered_at      timestamptz NOT NULL,
    crawled_at         timestamptz NULL,
    -- De-duplication + idempotency: a normalised URL exists at most once per job.
    CONSTRAINT uq_crawl_pages_job_url UNIQUE (job_id, url)
);

-- Progress counts and the "is anything still queued?" completion check.
CREATE INDEX IF NOT EXISTS ix_crawl_pages_job_status ON crawl_pages (job_id, status);
-- The page that released a depth can differ from the parent that discovered the URL.
ALTER TABLE crawl_pages ADD COLUMN IF NOT EXISTS released_by bigint NULL REFERENCES crawl_pages(id);
CREATE INDEX IF NOT EXISTS ix_crawl_pages_released_by ON crawl_pages (released_by);
-- Tree building.
CREATE INDEX IF NOT EXISTS ix_crawl_pages_parent ON crawl_pages (parent_page_id);

-- Every outgoing link of every crawled page (parent -> child), including external and not-followed links.
CREATE TABLE IF NOT EXISTS crawl_edges (
    job_id        uuid    NOT NULL REFERENCES crawl_jobs (id) ON DELETE CASCADE,
    from_page_id  bigint  NOT NULL REFERENCES crawl_pages (id) ON DELETE CASCADE,
    to_url        text    NOT NULL,
    is_internal   boolean NOT NULL,
    CONSTRAINT pk_crawl_edges PRIMARY KEY (from_page_id, to_url)
);

CREATE INDEX IF NOT EXISTS ix_crawl_edges_job ON crawl_edges (job_id);
