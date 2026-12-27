# AGENTS — job-platform-search-svc

> Search microservice. SRS: `job-platform-docs/docs/master-plan.md:166`, `docs/srs/en/{3-must-have-fr:SEARCH-01,8-system-architecture:8.4-8.5,10-appendices:D.1,6-nfr}`, `7-eir`. Git: `job-platform-docs/.github/git-strategy.md` (`feature/* → main`).

## Mise activation

Activate `mise` for bare `dotnet`/`infisical` without `mise exec`:

| Shell | Add to config file | Activate |
|-------|--------------------|----------|
| `bash` | `~/.bashrc` or `~/.bash_profile` | `eval "$(mise activate bash)"` |
| `zsh` | `~/.zshrc` | `eval "$(mise activate zsh)"` |
| `fish` | `~/.config/fish/config.fish` | `mise activate fish \| source` |
| `PowerShell` | `$PROFILE` | `mise activate pwsh \| Out-String \| Invoke-Expression` |

Agent uses `mise exec -- dotnet ...` / `mise exec -- infisical ...` due to non-interactive shell without `mise activate`; humans just use `dotnet` / `infisical` after `mise install`.

## Scope

`PBL6-18/19` MUST `SEARCH-01` — Elasticsearch indexing + keyword/location search, `Port 5003` `net10.0` `YARP gateway`. Owner TM2 W2. No PostgreSQL — ES + Redis only (stateless search proxy).

## Architecture — clean Api/Core/Infrastructure

```
src/Search.Api            → Web API (Program.cs + Swagger + /health; no JWT validation: the gateway authenticates)
src/Search.Core           → Domain (JobDocument DTO, SearchResult, SearchQuery)
src/Search.Infrastructure → Services (ElasticsearchService, RedisSearchCache — SHOULD W5)
tests/Search.Tests        → xunit
SearchService.sln         → mise run build/test
```

Dependency: `Api → Infrastructure → Core → SharedKernel` (`PackageReference JobPlatform.SharedKernel 0.5.0` via the GitHub Packages feed in `nuget.config`, never `ProjectReference` per `master-plan.md:132`). `MAINT-01` clean arch.

## SRS mapping (SEARCH-01)

- `GET /api/search/jobs?q={keyword}&location={city}&minSalary={n}&maxSalary={n}&skills={s1,s2}&skillOp={or|and}&region={north|central|south}&page={0}&size={20}` — full-text search with relevance scoring + filters (salary overlap; a job with only one salary end is open on the other, a job with neither never matches a salary filter; location, region, skills `skillOp=or` default / `and`, category, CSV multi-value employmentType/experienceLevel = OR), pagination (page 0-based, size default 20 max 100), returns `{ items, total, page, size, totalPages }`. With `q` and relevance sort it is **hybrid**: BM25 + kNN fused 40/60 (configurable, `HybridSearchOptions`), filters applied to both retrievers, keyword-only fallback on any embedding/kNN failure, candidate pool capped by `SEARCH_HYBRID_MAX_CANDIDATES`. Keyword matching requires every word (`minimum_should_match: 100%`); a vector-only job is added only when the keyword side is empty and its score clears `SEARCH_HYBRID_MIN_VECTOR_SCORE` (0.72), so a query cannot return the whole index. `region` keeps jobs whose location names a province of that region (`VietnamRegions` in Search.Core, the only such list: 34 current provinces plus former names; Thanh Hóa and Nghệ An are central); an unknown value is 400. Sent as a `wrapper` query because client 8.13.0 cannot write `intervals`. `location` is an exact phrase on any of `VietnamRegions.LocationNames`: the name without a leading "TP." / "Thành phố" / "Tỉnh", its joined "TP." form (one token to ICU), or, for any spelling of Ho Chi Minh City ("TP.HCM", "Sài Gòn", ...), every spelling of it. Real-ES tests run when `SEARCH_TEST_ELASTICSEARCH_URL` is set, else they are skipped.
- `GET /api/search/jobs/semantic?q={text}&size={1-20}` — kNN over the job embeddings (Active jobs only, no keyword or filters). Returns `{ items: [{ score, job }] }`, most similar first, no paging. 503 when the embedding service is down; there is no keyword fallback.
- `GET /api/search/suggest?q={prefix}` — autocomplete suggestions (top 5-10).
- Searchable fields: `title` (text, searchable+sortable), `description` (text, searchable), `company` (text, searchable+filterable+sortable), `location` (text, searchable+filterable+sortable), `salary_min/max` (numeric, filterable range), `category` (keyword, filterable+sortable), `employment_type` (keyword, filterable+sortable), `created_at` (date, sortable).
- Handle empty results gracefully: 200 OK with message "No jobs found matching your criteria".

## Elasticsearch (SRS 8.3.4, 8.4, infra `docker-compose.yml:44`)

- ES `8.13.2` single-node `http://localhost:9200` (`xpack.security.enabled=false`), index name `jobs` (`ELASTICSEARCH_INDEX` env var).
- Index mapping: text fields (`title`, `description`, `company_name`, `location`, `requirements`, `benefits`) use custom analyzer `vietnamese_icu` (`icu_tokenizer` + `icu_folding` — accent/case folding so typing without diacritics matches accented docs). Requires `analysis-icu` plugin in the custom ES image (`job-platform-infra/docker/es`, W6). `title`/`company_name`/`location` keep `.raw` keyword subfield for exact sort/filter.
- `embedding` → `dense_vector` (dims from ai-svc `GET /api/internal/embed/info` at startup, cosine, indexed). Written by search-svc for every document, from `JobEmbeddingText` (title, skills, description; first 55 words, the same cap as ai-svc chunks). A write whose embedding fails is not stored (`IndexJobAsync` returns false, bulk indexes nothing). An existing index whose `embedding` dims differ fails startup.
- `salary_min/max` → double, `category` → keyword, `employment_type` → keyword, `experience_level` → keyword, `status` → keyword, `recruiter_id` → keyword, `skills` → keyword (list, `lowercase_normalizer` so term filter is case-insensitive), `created_at/updated_at` → date.
- **Reindex note:** changing analyzer/mapping only applies when the index is created. Bump `ELASTICSEARCH_INDEX` (e.g. `jobs` → `jobs_v2`) so the initializer creates a fresh index with the new mapping; then copy the documents with `scripts/reindex_jobs.py` (`SOURCE_INDEX` = the old index; it posts through `/api/search/bulk-index` so every document gets its embedding). Never edit an existing index's mapping in place.
- `PERF-02 search p95<200ms` — keep queries efficient, avoid deep pagination (`from+size`), prefer `search_after` for large offsets. Endpoint guard: `page * size > 500` (`SearchQuery.MaxOffset`, computed as `long`) returns 400; `totalPages` counts only the pages under that cap (`500 / size + 1` at most) while `total` stays the real hit count. Measure with `python scripts/benchmark.py` — primary metric: cold (cache miss), `N=100`, `concurrency=1`; `--warm` measures the Redis cache-hit path (< 20ms); `SEARCH_URL` env first, `localhost:5003` is only the dev fallback. Run it against a running service with at least 50 indexed documents. PERF-02 is pending measured sign-off. ES query behaviour tests are skipped without a real cluster.

## Events — consumer (SRS 8.5)

- Consume `job.created` → index new document, `job.updated` → update document, `job.deleted` → delete document from ES index. Kafka topic `job-events` group `search-svc`.
- `job.external.upserted` (crawler, `Search.Infrastructure/Events/ExternalJobEvents.cs`) on the same `job-events` topic: index the scraped job under `_id` = `payload.jobId`, which must equal sha256(`sourceUrl`). Missing title or a bad id is Skipped; an index failure is Retried. Keeps `created_at` and `skills` from the indexed document. Golden contract also in `job-platform-crawler/tests/fixtures/job_external_upserted.v1.json`; keep the two identical.
- Idempotent consumers: use `job_id` as ES document `_id`.
- Upserts replace the whole document: `created_at` comes from the event's `CreatedAt` (SharedKernel 0.3.0+), else the indexed value; `skills` (never in job events) is kept from the indexed document (`JobDocumentMerge`). `OccurredAt` only sets `updated_at`.

## No hard-coding (STRICT — apply to every file you touch)

**NEVER** embed literal values for any of the following in source code (`.cs`, `.json`, `.yaml`, `.toml`, …):

| Category | Examples of forbidden literals |
|----------|--------------------------------|
| ES URL | `http://localhost:9200` |
| ES index name | `"jobs"` as a string literal outside config |
| Redis URL / host | `localhost:6379` |
| Secrets / passwords | any plain-text password, API key, JWT secret |
| Ports | `5003` |

**Always** read from `IConfiguration` / environment variables:

```csharp
// CORRECT — configuration first, env var fallback, no literal fallback
var esUrl = builder.Configuration["ELASTICSEARCH_URL"]
            ?? builder.Configuration["Elasticsearch:Url"]
            ?? throw new InvalidOperationException(
                "ES URL not configured. Set ELASTICSEARCH_URL.");

var indexName = builder.Configuration["ELASTICSEARCH_INDEX"]
                ?? throw new InvalidOperationException(
                    "ES index not configured. Set ELASTICSEARCH_INDEX.");
```

- `appsettings.json` MAY contain **placeholder comments** like `"<set via env>"` but MUST NOT contain real URLs, hostnames, or credentials.
- `appsettings.Development.json` MAY point to `localhost` **only** for local-dev convenience; never commit real passwords.
- The single source of truth for all env values is `../job-platform-infra/envs/.env.dev.example` — use `mise run sync-env` to pull it.
- Required env vars for this service: `ELASTICSEARCH_URL`, `ELASTICSEARCH_INDEX`, `REDIS_URL`, `AI_SERVICE_URL`, `AI_INTERNAL_TOKEN_FOR_SEARCH` (this service's bearer for ai-svc `/api/internal/embed`, named `<CALLEE>_INTERNAL_TOKEN_FOR_<CALLER>`; unset => every embedding call fails).
- Optional hybrid tuning (defaults in parentheses): `SEARCH_HYBRID_ENABLED` (true), `SEARCH_HYBRID_KEYWORD_WEIGHT` (0.4), `SEARCH_HYBRID_VECTOR_WEIGHT` (0.6), `SEARCH_HYBRID_MIN_VECTOR_SCORE` (0.72), `SEARCH_HYBRID_CANDIDATE_MULTIPLIER` (3), `SEARCH_HYBRID_MAX_CANDIDATES` (600), `SEARCH_HYBRID_MAX_CONCURRENT_EMBEDDINGS` (4), `SEARCH_HYBRID_EMBEDDING_QUEUE_TIMEOUT_MS` (200). A negative weight pair or 0/0 fails startup.
- Query embeddings (hybrid keyword and semantic text) go through `QueryEmbedder`: normalised text (trim, single spaces, lower-case, diacritics kept), cached 24 h in the search `IDistributedCache` under `search:emb:{model}:{dim}:{sha256}` (queries up to 256 chars), and at most `SEARCH_HYBRID_MAX_CONCURRENT_EMBEDDINGS` cache misses at once. A query that waits longer than the queue timeout is treated as embedding unavailable: hybrid answers with keywords only, semantic returns 503. Index-time document embedding does not go through it.

## 2026 best practice (NFR `MAINT`)

- `dotnet 10.0.100` `net10.0` `nullable enable` `ImplicitUsings` file-scoped namespace, `ProblemDetails` + `UseExceptionHandler` + `ILogger` JSON `ERROR/WARN/INFO/DEBUG`, `GET /health` per `8-system-architecture.md`.
- `dotnet build --warnaserror` + `dotnet format --verify-no-changes` (mise `build/test/format`), coverage `>70%` `MAINT-02`.
- ES client: `Elastic.Clients.Elasticsearch 8.*` (official .NET client).
- Never commit `.env` (`.gitignore`), `mise run sync-env` single source `../job-platform-infra/envs/.env.dev.example` (`ELASTICSEARCH_URL`, `ELASTICSEARCH_INDEX`, `REDIS_URL`).

## Workflow

```bash
mise trust && mise install
mise run sync-env && mise run verify
mise run build && mise run test && mise run format
mise run run  # http://localhost:5003/health → {"status":"ok","service":"search"}
```

`feature/* → main` (e.g., `feature/es-index-search`), PR must: Description/How to verify/Checklist `mise run build/test/format`.
