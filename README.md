# CineFind

Semantic film search ("what's that movie?"). Describe a half-remembered plot, mood or scene in plain language and get ranked matches from a corpus of about 5,000 films. Built on **.NET 10**, **PostgreSQL + pgvector** and local embedding models served by **Ollama**. Everything runs on free resources.

> **Status (Dec 2026):** Deployed (Phase 8.6): Azure Container Apps + Neon, see [docs/DEPLOY.md](docs/DEPLOY.md) and D-43.. See [Roadmap](#roadmap), [docs/DECISIONS.md](docs/DECISIONS.md) (why things are the way they are).
> This document describes the system as built. Where something is *intended but should be checked against the code*, it says **(verify)**.

## Contents
1. [Headline results](#headline-results)
2. [Architecture](#architecture)
3. [Repository layout](#repository-layout)
4. [Prerequisites](#prerequisites)
5. [Quick start](#quick-start)
6. [Configuration reference](#configuration-reference)
7. [Data model](#data-model)
8. [Ingestion pipeline](#ingestion-pipeline)
9. [Search algorithm](#search-algorithm)
10. [API](#api)
11. [Evaluation](#evaluation)
12. [Embedding-model bake-off](#embedding-model-bake-off)
13. [Testing](#testing)
14. [Operational notes and gotchas](#operational-notes-and-gotchas)
15. [Known limitations](#known-limitations)
16. [Roadmap](#roadmap)
17. [Licensing and attribution](#licensing-and-attribution)
18. [Changelog](#changelog)

---

## Headline results

Final configuration: `embeddinggemma`, Combined retrieval (film + chunk vectors), fixed 50-film pool, popularity weight `w = 0.04`. Golden set v2 (120 queries; `tune` 85 / `test` 35).

| top-1 | top-5 | top-10 | recall@50 | MRR@10 | tune MRR | test MRR |
|---|---|---|---|---|---|---|
| 85.8% (103/120) | 95.8% | 95.8% | 97.5% (117/120) | **0.902** | 0.906 | 0.893 |

By fame bucket (vote-count rank): famous 0.919, mid 0.895, obscure 0.874 MRR@10. Remaining misses (not in top 50): *Superman (1978)* (vocabulary gap: "alien on a farm"), *Oldboy* and *Dogville* (scene-level queries that no plot summary contains).

History (note: the golden set changed from 60 to 120 queries at "golden v2", so rows above/below that line are not comparable):

| step | MRR@10 | set |
|---|---|---|
| film-level vectors, title first in text (nomic) | 0.435 | 60 q |
| title/year removed from embedded text | 0.504 | 60 q |
| + popularity rerank (w=0.08) | 0.682 | 60 q |
| + Wikipedia Lead/Plot chunks (Combined) | 0.764 | 60 q |
| Combined, nomic, w=0 (balanced golden v2) | 0.694 | 120 q |
| Combined, **embeddinggemma**, w=0 | 0.856 | 120 q |
| Combined, embeddinggemma, **w=0.04** | **0.902** | 120 q |

Full experiment log: [`eval/RESULTS.md`](eval/RESULTS.md).

---

## Architecture

```
            INGESTION (offline, resumable, idempotent)
 TMDB API ──► TmdbClient ─► IngestRunner ─► Film rows + film vector
 Wikidata ─► WikipediaRunner (wiki-titles) ─► Film.WikipediaTitle
 Wikipedia ► ChunkRunner (wiki-plots) ─► FilmArticles (raw text) + FilmChunks (Lead/Plot, no vectors yet)
 Ollama ───► ChunkRunner (wiki-embed) ─► chunk vectors            (embeddinggemma, 768-d)

            QUERY (online)
 GET /api/search?q=… ─► SearchController ─► FilmSearchService
     prefix + embed query (Ollama)
     per film: distance = min(film vector, best Lead/Plot chunk vector)   [exact scan, cosine]
     pool = 50 nearest films  ─►  rerank: (1 - distance) + w·log10(votes)  ─►  top N  ─► SearchHit[]

            EVALUATION
 eval/golden.json ─► CineFind.Eval ─► same FilmSearchService ─► top-k, recall@50, MRR@10 (by type/fame/split)
```

External services: Ollama (Docker, GPU) at `http://localhost:11434`; Postgres + pgvector (Docker Compose) at `localhost:5433`.

---

## Repository layout

```
CineFind/
├──.github/workflows/ci.yml       build, test, docker build, GHCR push
├── CineFind.slnx
├── docker-compose.yml            Postgres + pgvector (pgvector/pgvector:pg17, host port 5433)
├── docs/
│    ├── DECISIONS.md              decision log (append-only)
│    ├── DEPLOY.md            
├── Dockerfile
├── deploy/ollama/Dockerfile      slim CPU-only Ollama image with embeddinggemma baked in
├── eval/
│   ├── golden.json               145 labelled queries (type, optional split)
│   ├── RESULTS.md                experiment log
│   ├── results/*.txt             raw eval outputs
│   └── wiki-samples/             saved Wikipedia articles for inspection (GITIGNORED, CC BY-SA text)
├── CineFind.Core/                shared library
│   ├── Film.cs, FilmChunk.cs, FilmArticle.cs, CineFindDbContext.cs
│   ├── AiOptions.cs              Ollama URL, model, document/query prefixes
│   ├── DocumentBuilder.cs        Film -> text that is embedded at film level
│   ├── GoldenSet.cs              loader + validator shared by Eval and tests
│   ├── IngestRules.cs            ingest skip/embed decision rules
│   ├── Wiki/PlotExtractor.cs     Lead + Plot extraction from Wikipedia plain text
│   ├── Wiki/Chunker.cs           sentence-aware chunking with overlap
│   ├── Search/                   IFilmSearchService, SearchHit, SearchOptions, SearchMode, FilmSearchService, Reranker.cs
│   └── Migrations/               EF Core migrations
├── data/
│   ├── extra-ids.json            curated TMDB ids + source tags (generated by extras-build)
│   ├── extras-unresolved.txt     list rows that could not be matched (generated)
│   └── lists/*.csv               optional curated lists: title,year[,imdbId[,tmdbId]]
├── CineFind.Api/                 ASP.NET Core Web API (controllers); currently GET /api/search
|   ├── wwwroot/
│       ├── index.html                static front-end
│       ├── img/tmdb-logo.svg         official TMDb logo necessary for attribution  
├── CineFind.Ingest/              console: TMDB ingest, Wikipedia titles/articles/chunks, embeddings
├── CineFind.Eval/                console: golden-set evaluation and miss diagnostics
├── CineFind.Bakeoff/             console: compares embedding models in isolated bk_* tables
├── CineFind.Tests/               xUnit unit, API and container integration tests
└── CineFind.Scratch/             Phase-1 throwaway (cosine similarity by hand); can be deleted
```

---

## Prerequisites

- **Docker Desktop** (running).
- **.NET 10 SDK** (`dotnet --list-sdks` shows `10.0.x`). Do not use .NET 11 for this repo (see gotchas).
- **Ollama** in a Docker container with GPU access (an RTX 3060 12 GB is the reference machine; a smaller embedding model also works on CPU, slowly):
  ```
  docker run -d --gpus=all -v ollama:/root/.ollama -p 11434:11434 --name ollama ollama/ollama
  docker exec ollama ollama pull embeddinggemma
  ```
- **EF tool:** `dotnet tool install --global dotnet-ef --version 10.0.0`
- **TMDB** account with an *API Read Access Token* (the long bearer token, not the short API key).
- **Wikimedia** account with an *owner-only OAuth 2.0 access token* (register at `meta.wikimedia.org/wiki/Special:OAuthConsumerRegistration/propose/oauth2`, tick "for use only by <you>"). Required for the Wikipedia steps only.

## Quick start

From a clean clone (all commands from the repo root; Git Bash syntax):

```bash
# 1. Database
docker compose up -d

# 2. Secrets (stored outside the repo by user-secrets; repeat per project)
cd CineFind.Ingest
dotnet user-secrets init
dotnet user-secrets set "ConnectionStrings:Default" "Host=localhost;Port=5433;Database=cinefind;Username=cinefind;Password=cinefind"
dotnet user-secrets set "Tmdb:ReadAccessToken" "<token>"
dotnet user-secrets set "Wikimedia:Contact" "<your email or URL>"
dotnet user-secrets set "Wikimedia:AccessToken" "<token>"
cd ..
# CineFind.Api, CineFind.Eval and CineFind.Bakeoff need only ConnectionStrings:Default.

# 3. Schema
dotnet ef database update -p CineFind.Core -s CineFind.Api

# 4. Data (first run takes hours; every step is resumable)
cd CineFind.Ingest
dotnet run                                   # TMDB discover -> details -> film documents -> film vectors   (~30-40 min)
dotnet run -- --Mode=wiki-titles             # Wikidata -> English Wikipedia titles (~100 requests)
dotnet run -- --Mode=wiki-plots              # article text + Lead/Plot chunks   (~1.5-2 h, ~1.25 s/film)
dotnet run -- --Mode=wiki-embed              # chunk vectors                      (~13 min at ~41 texts/s)
cd ..

# 5. Evaluate
dotnet run --project CineFind.Eval -- eval/golden.json | tee eval/results/latest.txt

# 6. Run the API (port: see CineFind.Api/Properties/launchSettings.json; 5112 during development)
dotnet run --project CineFind.Api
curl.exe -G "http://localhost:5112/api/search" --data-urlencode "q=a thief enters dreams to plant an idea"
```

PowerShell note: set environment variables with `$env:Name="value"` instead of `Name=value command`.

---

## Run with Docker

```
dotnet build ; dotnet test        # laptop and desktop
# desktop: stop any `dotnet run` of the API first (port 5112), Ollama container running
docker compose --profile app up -d --build
curl.exe -i http://localhost:5112/health
curl.exe -G "http://localhost:5112/api/search" --data-urlencode "q=a thief enters dreams to plant an idea" --data-urlencode "limit=2"
docker compose --profile app exec api id -u      # expect a non-zero number (non-root)
docker compose --profile app logs api --tail 20  # no query text in logs
docker compose --profile app down                # keeps pgdata
```
---

## Deployment
Live demo: https://cinefind.purplesand-ad7b1756.southeastasia.azurecontainerapps.io/ (scale-to-zero: the first request after idle is slow while the container starts).

Azure Container Apps (Consumption, Southeast Asia): one app, two containers sharing localhost. `api` (image built by CI, from GHCR) and `ollama` (CPU-only, `embeddinggemma` baked in, private ACR). Database: Neon Free (Postgres 17 + pgvector, Singapore). Free hosts have no GPU, so queries are embedded on CPU (about 0.1 s warm); the eval is identical to GPU (RESULTS 13). Runbook: [docs/DEPLOY.md](docs/DEPLOY.md).

Pushes to main deploy automatically (CI job deploy: OIDC login, image update, search smoke test).

---

## Configuration reference

Configuration is .NET `IConfiguration`: user-secrets, environment variables (`Section__Key`) and command-line (`--Section:Key=value`; Ingest only). **Verify defaults against the code.**

| Key | Default | Used by | Meaning |
|---|---|---|---|
| `ConnectionStrings:Default` | none | all | Npgsql `key=value` string (a `postgresql://` URI does not work) |
| `Tmdb:ReadAccessToken` | none | Ingest | TMDB bearer token |
| `Wikimedia:Contact` | none | Ingest | email/URL placed in the User-Agent (required; a fake contact gets rate-limited) |
| `Wikimedia:AccessToken` | none | Ingest | owner-only OAuth2 token (sent as Bearer) |
| `Ai:OllamaUrl` | `http://localhost:11434` | all | Ollama endpoint |
| `Ai:EmbeddingModel` | `embeddinggemma` | all | model tag; also stored per row in `EmbeddingModel` |
| `Ai:DocumentPrefix` | `title: none \| text: ` | Ingest | prepended to every text at embed time (not stored) |
| `Ai:QueryPrefix` | `task: search result \| query: ` | Api, Eval | prepended to every query |
| `Search:PopularityWeight` | `0.04` | Api, Eval | weight `w` in the rerank |
| `Search:Mode` | `Combined` | Api, Eval | `FilmOnly`, `ChunksOnly`, `Combined` |
| `Search:PoolSize` | `50` | Api, Eval | candidates reranked |
| `Search:ChunkSections` | `Lead,Plot` | Core | sections searched at chunk level |
| `Ingest:TargetCount` | `5000` | Ingest | films to discover |
| `Embed:Sections` | `Lead,Plot` | Ingest | sections embedded by `wiki-embed` |
| `Plots:Limit` | unlimited | Ingest | cap for `wiki-plots` (trial runs) |
| `Mode` | `ingest` | Ingest | `ingest`, `wiki-probe`, `wiki-titles`, `wiki-sample`, `wiki-plots`, `wiki-embed` |
| `Eval:Split` | all | Eval | `tune` or `test` |
| `Eval:Diagnose` | `false` | Eval | print true rank/similarity for every miss |
| `Bakeoff:Model`, `Bakeoff:Tag`, `Mode` | none | Bakeoff | profile slug, optional tag override, `embed` or `eval` (env vars) |
| `Ingest:ExtraIdsFile` | none | Ingest | JSON `[{"tmdbId":…,"source":"…"}]` unioned into the discover set |
| `Extras:Counts` | `hi=300,ta=50,te=50,ml=50,kn=50` | Ingest (`extras-build`) | films per original language |
| `Extras:ListsDir` | `../data/lists` | Ingest (`extras-build`) | curated CSV lists |
| `Extras:Output` / `Extras:Unresolved` | `../data/extra-ids.json` / `../data/extras-unresolved.txt` | Ingest (`extras-build`) | output files |
| `RateLimit:PermitLimit` | `30` | Api | max requests per window |
| `RateLimit:WindowSeconds` | `60` | Api | rate-limit window length in seconds |
| `Cors:AllowedOrigins` | none | Api | allowed cross-origin origins |
| `HttpsRedirection` | `true` | Api | redirect HTTP requests to HTTPS |
| `Search:IncludeDetails` | `false` | Api | include extra film details in search results (forced on by the API) |

---

## Data model

Three tables (EF Core code-first; vectors via `Pgvector.EntityFrameworkCore` 0.3.0; every `DbContext` must call `UseNpgsql(..., o => o.UseVector())`).

**`Films`** (about 5,900 rows)
`Id`, `TmdbId` (unique), `Title`, `OriginalTitle`, `Year`, `RuntimeMinutes`, `OriginalLanguage`, `VoteAverage`, `VoteCount`, `Tagline`, `Overview`, `Genres[]`, `Keywords[]`, `Directors[]`, `LeadCast[]` (top 8), `PosterPath` (null -> not fetched, "" -> TMDb doesn't have) `Collections[]`, `WikidataId`, `WikipediaTitle`, `WikipediaFetchedAtUtc`, `DocumentText`, `DocumentHash` (SHA-256 of `DocumentText`), `EmbeddingModel`, `Embedding vector(768)` (HNSW, cosine), `FetchedAtUtc`.

**`FilmChunks`** (about 27.4k rows): `Id`, `FilmId` (FK, cascade), `Section` (`Lead` or `Plot`), `ChunkIndex`, `Text`, `TextHash`, `EmbeddingModel`, `Embedding vector(768)` (HNSW, cosine). Unique `(FilmId, Section, ChunkIndex)`.

**`FilmArticles`** (about 5,900 rows): `FilmId` (PK/FK), `SourceTitle`, `Text` (full Wikipedia plain text), `FetchedAtUtc`. Stored so new sections can be chunked later with zero network cost. Needed only for re-chunking; chunks carry their own text.

`DocumentText` is built by `DocumentBuilder.Build(film)` and deliberately **omits title and year** (they hurt retrieval; see decisions). Layout, skipping empty parts:
```
"Tagline"
Overview
Genres: a, b.
Directed by X.
Starring A, B, C, D, E.
Themes: up to 10 keywords.
<reception phrase>      >=8.0 "Widely regarded as a classic." | >=7.3 "Critically acclaimed." | >=6.5 "Well received." | >=5.5 "Mixed reception." | else "Poorly received."
```
Line endings are always `\n` so hashes are identical on Windows, Linux and CI. The embedding prefix is **not** part of the stored text.

---

## Ingestion pipeline

All steps live in `CineFind.Ingest`; `Mode` selects the step. All are resumable; Ctrl+C is safe.

| Mode | What it does |
|---|---|
| *(default)* `ingest` | TMDB `discover/movie?sort_by=vote_count.desc&include_adult=false&language=en-US` (max 500 pages) until `TargetCount` ids; **rebuild pass** (re-derives every stored film (not just the discover window)); then fetch loop: skip films that are fresh (<30 days), embedded and on the same model; otherwise `movie/{id}?append_to_response=credits,keywords,external_ids`, skip empty overviews, upsert, embed in batches of 32. 100 ms between calls; 429/5xx retried with exponential backoff (5 tries). |
| `wiki-probe` | Verifies the Wikimedia token (`userinfo`) and fires N sequential requests to observe latency/429s. |
| `wiki-titles` | Films with `WikidataId` and no `WikipediaTitle`: Wikidata `wbgetentities` (50 ids per call, `sitelinks`, `enwiki`) -> `Film.WikipediaTitle`. Prints coverage (99.7% at last run; ~13 multi-part films have no title). |
| `wiki-sample` | Saves a few articles to `eval/wiki-samples/` for inspection (gitignored). |
| `wiki-plots` | Films with a title and no `WikipediaFetchedAtUtc`, most-voted first: fetch plain-text article (`prop=extracts&explaintext=1&exsectionformat=wiki&redirects=1`), store in `FilmArticles`, extract Lead + Plot, chunk, replace the film's `FilmChunks` (no vectors), stamp the film. Stops cleanly on 429 and resumes next run. 250 ms between requests. |
| `wiki-embed` | Embeds chunks with no vector or a different model, in batches of 32, checking the dimension is 768. |
| `extras-build` | TMDB discover per original language plus optional CSV lists, writes the two files in `data/` |
| `posters` | One-off backfill via movie/{id} for films whose PosterPath is NULL; resumable.

**Sequence.**
`extras-build` → `ingest` → `wiki-titles` → `wiki-plots` → `wiki-embed` → `ingest` again (Lead fallback).

**PlotExtractor.** Lead = first paragraph of the article. Plot = the first level-2 heading matching, in priority order, `Plot`, `Plot summary`, `Synopsis`, `Premise`, `Story`, `Storyline`, `Summary`, up to the next level-2 heading; sub-headings inside are removed but their text kept. Headings look like `== Plot ==` / `=== Sub ===`; paragraphs are separated by single `\n`.

**Chunker.** Splits into sentences (newline = boundary; "Mr.", "Dr.", "U.S." etc. do not split), packs whole sentences up to 180 words, carries the last sentences (up to 30 words) into the next chunk as overlap, never emits a chunk made only of overlap. Typical film: 1 Lead chunk + 4-5 Plot chunks (5.7 chunks/film at trial; 27.4k total).

**Wikimedia access.** Anonymous or fake-contact traffic is rate-limited hard (HTTP 429 after a couple of requests in testing). Use a real contact in the User-Agent (`CineFind/0.1 (<contact>) dotnet`) and the owner-only OAuth token. Requests are sequential. Exact quotas were not published where we could read them; treat the numbers above as measured, not guaranteed.

---

## Search algorithm

`FilmSearchService.SearchAsync(query, limit)`:

1. Embed `Ai:QueryPrefix + query` with the configured model.
2. In one exact (non-indexed) EF query compute, per film: `FilmDistance` (cosine distance to the film vector) and `ChunkDistance` (minimum distance over its Lead/Plot chunks). Mode `Combined` uses `min(FilmDistance, ChunkDistance)`; `FilmOnly` / `ChunksOnly` use one of them.
3. **Pool:** the `PoolSize` (50) nearest films by that distance. *Popularity never decides who enters the pool.*
4. **Rerank** the pool in memory: `score = (1 - distance) + w * log10(max(VoteCount, 1))`.
5. Return the top `limit` as `SearchHit(TmdbId, Title, Year, Score)`.

Why exact scans: at ~5k films and ~27k chunks they take milliseconds, and approximate (HNSW) search measurably lost recall in testing (default `hnsw.ef_search` is 40). The HNSW indexes exist but the Combined query does not use them. Revisit if the corpus grows by an order of magnitude (ANN candidate generation, then exact rerank).

`SearchHit.Score` is the *boosted* score, not a cosine. A raw `Similarity` field is needed before any "I don't know" threshold is added (planned).

Only films and chunks whose EmbeddingModel equals Ai:EmbeddingModel are scanned.

---

## API

`CineFind.Api` (controllers). Registers `CineFindDbContext`, the Ollama embedder (`IEmbeddingGenerator<string, Embedding<float>>`), `IFilmSearchService` and the `Search`/`Ai` options **(verify the API registers `Configure<SearchOptions>` and `Configure<AiOptions>`; without it the code defaults apply)**.

```

GET /api/search?q=<text>&limit=<1-20, default 5>        (q required, max 500 chars)
200 [ { tmdbId, title, year, score, similarity, genres[], directors[], posterPath, overview, wikipediaTitle, matchedSection, matchedExcerpt } ]
400 application/problem+json (validation)  429 (rate limit, Retry-After)  503 (Ollama/DB unavailable)  500
GET /health   liveness

```

---

## Front End

wwwroot/index.html is a static page with hash routing, light/dark theme, and extension points (VIEWS, CARD_ACTIONS, api). The TMDB logo lives in wwwroot/img/tmdb-logo.svg.

---

## Evaluation

`eval/golden.json`: JSON array of `{ "query", "expected": "Title (Year)", "type", "split"? }`.
- `expected` must match the database title exactly (TMDB spelling, e.g. `WALL·E (2008)`). A **label guard** aborts the run and lists any label not in the database.
- `type`: `plot` (events/premise), `vibe` (mood/themes), `detail` (a scene/ending/object), `meta` (contains year/actor/director/etc.). Current mix: about 90 plot, 17 vibe, 7 detail, 6 meta.
- `split`: `test` = blind queries (only the summary numbers may be looked at while tuning); anything else is `tune`. About 85/35.
- **Fame bucket** is derived from the database, not hand-tagged: rank by `VoteCount`: top 500 = `1-famous`, 501-2000 = `2-mid`, rest = `3-obscure` (still fairly well-known: the corpus is the top 5,000).

Metrics: top-1/5/10, recall@50 (found anywhere in the first 50 results), MRR@10 (1/rank within top 10, else 0). Printed overall, excluding `meta`, and by type/fame/split with counts (N is small: one query = 0.8 points overall, far more in small buckets). **Differences under about 3-5 points are noise.**

Run: `dotnet run --project CineFind.Eval -- eval/golden.json`. `Eval__Split=test` restricts to a split; `Eval__Diagnose=true` prints, for each miss, the expected film's true rank, chunk count, article title and similarity gap. The mode/weight matrix is hard-coded in `CineFind.Eval/Program.cs`. Invariant: with `PoolSize` equal to the evaluated K (50), recall@50 must be identical across weights within a mode; a difference means the pool is not fixed.

Rules that protect the numbers: never edit `golden.json` to fit the system; write new queries from memory without reading the film's TMDB/Wikipedia text; label every new query with `type` and `split`; log every experiment in `eval/RESULTS.md`.

---

## Embedding-model bake-off

`CineFind.Bakeoff` embeds every chunk and film document with a candidate model into its own `bk_<slug>_chunks` / `bk_<slug>_films` tables (raw SQL; production tables untouched) and runs the Combined evaluation (w=0). Profiles (slug, tag, dims, document prefix, query prefix) are defined at the top of `Program.cs`.

```bash
Mode=embed Bakeoff__Model=nomic dotnet run --project CineFind.Bakeoff
Mode=eval  Bakeoff__Model=nomic dotnet run --project CineFind.Bakeoff
```

Results (120 queries, Combined, w=0, Ollama in Docker, RTX 3060):

| model | dims | top-1 | top-5 | recall@50 | MRR@10 | test MRR | score spread top1-top50 | embed/s |
|---|---|---|---|---|---|---|---|---|
| nomic-embed-text | 768 | 60.8 | 82.5 | 93.3 | 0.694 | 0.702 | 0.073 | 61 |
| bge-m3 | 1024 | 58.3 | 78.3 | 90.8 | 0.671 | 0.733 | 0.095 | 32 |
| qwen3-embedding:0.6b | 1024 | 66.7 | 83.3 | 98.3 | 0.738 | 0.745 | 0.143 | 34 |
| mxbai-embed-large | 1024 | 70.8 | 90.0 | 97.5 | 0.789 | 0.785 | 0.127 | 34 |
| **embeddinggemma** | 768 | **78.3** | **95.0** | 97.5 | **0.852** | **0.855** | 0.172 | 41 |

Caveats: per-model prefixes came from third-party docs and may handicap some candidates; the nomic row reproduces the production number exactly (harness check). Record the exact model digest (`ollama show embeddinggemma`) in `RESULTS.md`. embeddinggemma has the same 768 dimensions as the schema, so switching needed no migration. A model with different dimensions requires a migration and changing `ExpectedDims` (hard-coded to 768 in the runners).

---

## Testing

`dotnet test` (xUnit). Unit: `PlotExtractorTests`, `ChunkerTests`, `DocumentBuilderTests`, `RerankerTests`, `IngestRulesTests`, `GoldenSetTests` (also validates `eval/golden.json`: shape, type, split, duplicates). API: `SearchApiTests` (`WebApplicationFactory`, fake `IFilmSearchService`). Integration: `SearchIntegrationTests` starts `pgvector/pgvector:pg17` via Testcontainers, applies the real migrations, seeds vectors at known angles from a fixed query vector and checks the exact-scan ordering, pool fixing (popularity cannot change pool membership), rerank, model and section filters. Container tests need Docker and are skipped without it (laptop); run on the desktop with Docker Desktop running. Fixtures are hand-written: never commit real Wikipedia text.

**CI:** `.github/workflows/ci.yml` runs on push/PR to `main`. Job `test` builds and runs the whole suite on `ubuntu-latest` (Testcontainers uses the runner's Docker) and fails if any test is skipped. Job `docker` builds the image, smoke-tests `/health`, and on push to `main` pushes `ghcr.io/<owner>/<repo>:sha-<short>` and `:latest`. The GPU eval is not part of CI.

Still missing: `PlotExtractor`/`Chunker` heading edge cases from the no-plot films.

---

## Operational notes and gotchas

- **Pin everything to 10.x.** EF Core 11 exists on NuGet; an unpinned `dotnet add package` pulls it and breaks the build (`NU1202`, "Method not found"). Use `--version 10.0.0` (or a 10.x), keep `dotnet-ef` at 10.0.0, `Pgvector.EntityFrameworkCore` at 0.3.0.
- `UseVector()` is required on every DbContext/NpgsqlDataSource.
- **Any change to `DocumentBuilder`, the prefixes or the model needs a re-embed.** Ingest's rebuild pass handles film vectors; `wiki-embed` handles chunks (it re-embeds rows whose `EmbeddingModel` differs).
- Hashes must not depend on the OS: use `\n`, never `AppendLine`.
- Windows: Git Bash and PowerShell differ (env-var syntax, multi-source `mv`). Postgres is exposed on host port **5433** to avoid clashes.
- Wikimedia 429s: real contact + token; stop and resume later.
- Never commit secrets. `.env*` and user-secrets stay local. Never paste real tokens or connection strings into chats.
- EF logs every SQL command at Info; Ingest filters `Microsoft.EntityFrameworkCore.Database.Command` to Warning.
- TMDB titles differ from common spellings (`WALL·E`, `Harry Potter and the Philosopher's Stone`); copy labels from the database.
- Eval numbers are only comparable within the same golden-set version, the same pool mode (exact vs approximate) and the same model/prefix.

## Known limitations

- Corpus is the top 5,000 TMDB films. Extended by an addition of ~700 Indian cinema films and a gated inclusion of BFI250 and AFI100 lists: "obscure" here is relative; truly obscure films are absent.
- 23 films have no Plot section (documentaries, reunions, anthologies) and ~13 have no English article; they rely on TMDB text and the Lead chunk.
- Scene-level (`detail`) queries are weak (plot summaries rarely contain them). Queries with a large vocabulary gap ("alien on a farm" vs "Kal-El in Kansas") can miss.
- `SearchHit.Score` is not a cosine; no abstention ("I don't know") yet.
- No auth yet.
- Duplicate `Title (Year)` pairs exist in the corpus; label matching uses the first by vote count.
- Films with no English overview and no Wikipedia Lead stay unembedded and are invisible to search.
- Rows that left the top-5,000 window are not refreshed from TMDB.
- Hosted on free tiers: the first request after idle is slow (container start and model load); Neon Free is 1 GB; per-IP rate limiting behind the Azure ingress depends on forwarded headers (unverified).

## Roadmap

v1 (live): documentation remaining. v2: FindSimilar, TasteMatch (Letterboxd/IMDb CSV taste profiles), LLM filter extraction ("mood finder"), cited Q&A with spoiler-safe mode.

## Licensing and attribution

- **TMDB:** "This product uses the TMDB API but is not endorsed or certified by TMDB." plus the TMDB logo must appear in an About/Credits page. Data must be refreshed (a third-party summary of the terms says within six months; re-check the current terms). Use is retrieval only, not model training.
- **Wikipedia text** (Lead/Plot chunks, stored articles) is CC BY-SA 4.0: attribute with a link to the source article wherever an excerpt is shown, and do not commit article text.
- **IMDb datasets** (if used for list building): personal, non-commercial use only; do not scrape.
- Do not use scraped reviews, scripts or subtitles.
- The code in this repository is the author's; add a LICENSE before publishing.

## Changelog

- 2026-11-25: initial project scaffolding and Scratch experiment.
- 2026-12-07: initial documentation of the retrieval core (Phases 0-5, bake-off, golden v2).
- 2026-12-09: curated corpus increment: `ExtraIdsFile`, `Films.Collections`, Wikipedia-Lead overview fallback, `extras-build` (700 ids: hi 500, ta/te/ml/kn 50); rebuild pass over all stored films; search restricted to the configured model. D-29 to D-31; RESULTS 10a-10c pending.
- 2026-12-10: Phase 8.1 complete: AFI100 and BFI250 inclusion in the corpus; golden v3 (145), model-guarded search; D-29 to D-34.
- 2026-12-10: Phase 8.2 (tag `phase8-2`): test suite and testability refactors.
  - Core: `Search/Reranker.cs` (pure distance/score/rerank), `IngestRules.cs` (`CanSkipFetch`, `NeedsEmbedding`), `GoldenSet.cs` (loader + validator shared by Eval and tests). `FilmSearchService`, `IngestRunner` and `CineFind.Eval` now call them; behavior unchanged (eval 12a = 11a: top-1 76.6, MRR 0.818 on golden v3).
  - `SearchOptions.PopularityWeight` code default 0.08 -> 0.04 (matches D-19).
  - `IFilmSearchService`: removed the throwing default body, so a missing implementation is now a compile error.
  - Api: `public partial class Program` for `WebApplicationFactory`.
  - Tests: `DocumentBuilderTests` (layout, caps, tiers at 5.5/6.5/7.3/8.0, no `\r`, fallback), `RerankerTests`, `IngestRulesTests`, `GoldenSetTests` (validates the real `golden.json`), `SearchApiTests` (fake search service), `SearchIntegrationTests` (pgvector container, deterministic vectors: exact scan, pool fixing, rerank, model and section filters, real migrations).
  - New test packages: `Microsoft.AspNetCore.Mvc.Testing` (10.x), `Testcontainers.PostgreSql` 4.17.0. Container tests skip when Docker is unavailable.
  - Not done: `PlotExtractor`/`Chunker` heading edge cases from the 23 no-plot films; CI run of the suite (8.5).
- 2026-12-11: Phase 8.3a: /health, ProblemDetails exception handler (503 for Ollama/DB failures), config-driven CORS, rate limiter on /api/search, query validation (max 500), latency/count logging without query text, Configure<SearchOptions>, SearchHit.Similarity plus details (genres, directors, overview, wikipediaTitle, matchedSection, matchedExcerpt).

- 2026-12-11: Phase 8.3b: multi-stage non-root Dockerfile, .dockerignore, compose profile app (API + Postgres, Ollama on host), HttpsRedirection switch.

- 2026-12-12: Phase 8.4: static front-end (search, cards with posters, light/dark, credits with TMDB/Wikipedia attribution); Films.PosterPath + migration; --Mode=posters backfill; API returns posterPath.

- 2026-12-12: Phase 8.5 (tag `phase8-5`): GitHub Actions CI (`ci.yml`): restore/build/test with Testcontainers, skip-guard, Docker build + `/health` smoke test, GHCR push on `main`. Actions pinned: checkout v7, setup-dotnet v6, docker setup-buildx v4, login v4, metadata v6, build-push v7. Migration bundle deferred to 8.6 (D-42).

- 2026-12-13: Phase 8.6 (tag `phase8-6`): deployed. Azure Container Apps (API + CPU Ollama sidecar, scale-to-zero, Southeast Asia) + Neon Free (Singapore). Slim Ollama image (`deploy/ollama/Dockerfile`, 646 MB compressed), runbook `docs/DEPLOY.md`, D-43. Eval on CPU identical to GPU (RESULTS 13). Deploy is manual (no CD job).

- 2026-12-14: CD: `deploy` job in `ci.yml` (OIDC login as a dedicated managed identity, `az containerapp update` of the api image to the just-built `sha-<7>`, search smoke test); D-44, `docs/DEPLOY.md`. Ollama image, data and migrations remain manual.