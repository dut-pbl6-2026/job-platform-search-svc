# job-platform-search-svc

Search service for the Vietnam Job Platform: hybrid keyword and vector job search on Elasticsearch, with a Redis cache. .NET 10, port 5003.

## Run

Prerequisites: `mise`, Elasticsearch with the `analysis-icu` plugin and Redis (both from the infra stack), ai-svc for embeddings, and `GITHUB_TOKEN` with `read:packages` for NuGet restore.

```bash
mise trust && mise install
mise run sync-env     # writes .env; or export the variables below
mise run run          # http://localhost:5003/health
```

## Test

```bash
mise run build && mise run test && mise run format
```

Tests against a real Elasticsearch run only when `SEARCH_TEST_ELASTICSEARCH_URL` is set.

## Configuration

`mise run run` loads the repo-root `.env` if it exists (its values override exported variables); a bare `dotnet run` does not. `mise run sync-env` (with the infra repo cloned next to this one; Git for Windows on Windows) writes `.env` with the dev values.

| Variable | Notes |
|---|---|
| `ELASTICSEARCH_URL`, `ELASTICSEARCH_INDEX` | Development defaults: `http://localhost:9200`, `jobs` |
| `AI_SERVICE_URL`, `AI_INTERNAL_TOKEN_FOR_SEARCH` | Embeddings; documents are not indexed without them |
| `REDIS_URL` | Optional; enables the cache |

Ranking settings, reindexing and the latency benchmark: see [AGENTS.md](AGENTS.md).

## More

- Full stack: [job-platform-infra](https://github.com/dut-pbl6-2026/job-platform-infra#readme)
- Specification: [job-platform-docs](https://github.com/dut-pbl6-2026/job-platform-docs)
