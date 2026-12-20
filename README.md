# CineFind

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/img/CineFind-dark.svg">
    <img alt="CineFind" src="docs/img/CineFind.svg" height="64">
  </picture>
</p>

Semantic film search ("what's that movie?"). Describe a half-remembered plot, mood or scene in plain language and get ranked matches from a corpus of about 5,900 films. Built on **.NET 10**, **PostgreSQL + pgvector** and local embedding models served by **Ollama**. Everything runs on free resources.

**Live demo:** https://cinefind.purplesand-ad7b1756.southeastasia.azurecontainerapps.io/ (free tier, scale-to-zero: the first request after idle is slow).

> **Status (Dec 2026):** v1 is live (Phases 8.1 to 8.6, automatic deploy via D-44). Remaining: README/docs polish (8.7). See [Roadmap](#roadmap), [docs/DECISIONS.md](docs/DECISIONS.md) (why things are the way they are) and [docs/DEPLOY.md](docs/DEPLOY.md) (deployment runbook). MIT licensed.
>
> This document describes the system as built. Where something is *intended but should be checked against the code*, it says **(verify)**.

## Contents
1. [Headline results](#headline-results)
2. [Architecture](#architecture)
3. [Repository layout](#repository-layout)
4. [Prerequisites](#prerequisites)
5. [Quick start](#quick-start)
6. [Run with Docker](#run-with-docker)
7. [Deployment](#deployment)
8. [Configuration reference](#configuration-reference)
9. [Data model](#data-model)
10. [Ingestion pipeline](#ingestion-pipeline)
11. [Search algorithm](#search-algorithm)
12. [API](#api)
13. [Front end](#front-end)
14. [Evaluation](#evaluation)
15. [Embedding-model bake-off](#embedding-model-bake-off)
16. [Testing](#testing)
17. [Operational notes and gotchas](#operational-notes-and-gotchas)
18. [Known limitations](#known-limitations)
19. [Roadmap](#roadmap)
20. [Licensing and attribution](#licensing-and-attribution)
21. [Changelog](#changelog)

---

## Headline results

Final configuration: `embeddinggemma`, Combined retrieval (film + chunk vectors), fixed 50-film pool, popularity weight `w = 0.04`. Golden set v3 (145 queries; `tune` 100 / `test` 45) on a corpus of 5,924 films.

| top-1 | top-5 | top-10 | recall@50 | MRR@10 | tune MRR | test MRR |
|---|---|---|---|---|---|---|
| 76.6% (111/145) | 89.0% | 89.7% | 95.2% (138/145) | **0.818** | 0.836 | 0.777 |

By fame bucket (vote-count rank): famous 0.919, mid 0.873, obscure 0.669 MRR@10. v3 is not comparable with the earlier rows: it adds 25 Indian-cinema queries (10 of them blind) and about 700 curated films, and these score lower than the English-language set. On v2 (120 queries, 5,039 films) the same configuration scored top-1 85.8% and MRR@10 0.902.

Known misses: scene-level queries (*Oldboy*, *Dogville*), vocabulary gaps (*Superman (1978)*: "alien on a farm"), and two blind Indian-cinema queries (*Dhoom (2004)*, *Gangs of Wasseypur - Part 1 (2012)*). Per-language numbers are still to do.

History (the golden set changed from 60 to 120 queries at "golden v2" and to 145 at "golden v3", so rows are only comparable within the same set):

| step | MRR@10 | set |
|---|---|---|
| film-level vectors, title first in text (nomic) | 0.435 | 60 q |
| title/year removed from embedded text | 0.504 | 60 q |
| + popularity rerank (w=0.08) | 0.682 | 60 q |
| + Wikipedia Lead/Plot chunks (Combined) | 0.764 | 60 q |
| Combined, nomic, w=0 (balanced golden v2) | 0.694 | 120 q |
| Combined, **embeddinggemma**, w=0 | 0.856 | 120 q |
| Combined, embeddinggemma, **w=0.04** | **0.902** | 120 q |
| + 700 Indian-cinema films, AFI 100 / BFI 250, golden v3, w=0.04 | **0.818** | 145 q |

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

Local development: Ollama (Docker, GPU) at `http://localhost:11434`; Postgres + pgvector (Docker Compose) at `localhost:5433`.

Production: Azure Container Apps (API container + CPU-only Ollama sidecar on localhost) and Neon Free Postgres; see [Deployment](#deployment).

---

## Repository layout

```
CineFind/
├── .github/workflows/ci.yml      build, test, docker build, GHCR push, deploy
├── CineFind.slnx
├── LICENSE                       MIT
├── docker-compose.yml            Postgres + pgvector (pgvector/pgvector:pg17, host port 5433); profile `app` adds the API
├── Dockerfile                    API image (multi-stage, non-root)
├── deploy/ollama/Dockerfile      slim CPU-only Ollama image with embeddinggemma baked in
├── docs/
│   ├── DECISIONS.md              decision log (append-only)
│   └── DEPLOY.md                 deployment runbook (Azure Container Apps + Neon, CD setup)
├── eval/
│   ├── golden.json               145 labelled queries (type, optional split)
│   ├── RESULTS.md                experiment log
│   ├── results/*.txt             raw eval outputs
│   └── wiki-samples/             saved Wikipedia articles for inspection (GITIGNORED, CC BY-SA text)
├── data/
│   ├── extra-ids.json            curated TMDB ids + source tags (generated by extras-build)
│   ├── extras-unresolved.txt     list rows that could not be matched (generated)
│   └── lists/*.csv               curated lists: title,year[,imdbId[,tmdbId]]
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
├── CineFind.Api/                 ASP.NET Core Web API (controllers): GET /api/search, GET /health, static front-end
│   └── wwwroot/
│       ├── index.html            static front-end
│       └── img/tmdb-logo.svg     official TMDB logo (required for attribution)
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
- **Ollama** in a Docker container with GPU access (an RTX 3060 12 GB is the reference machine; the model also runs on CPU, see [Deployment](#deployment)):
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
dotnet run -- --Mode=extras-build                             # curated ids -> ../data/extra-ids.json (Indian cinema, AFI 100, BFI 250)
dotnet run -- --Ingest:ExtraIdsFile=../data/extra-ids.json    # TMDB discover -> details -> film documents -> film vectors   (~30-40 min)
dotnet run -- --Mode=wiki-titles                              # Wikidata -> English Wikipedia titles (~100 requests)
dotnet run -- --Mode=wiki-plots                               # article text + Lead/Plot chunks   (~1.5-2 h, ~1.25 s/film)
dotnet run -- --Mode=wiki-embed                               # chunk vectors                      (~13 min at ~41 texts/s)
dotnet run -- --Ingest:ExtraIdsFile=../data/extra-ids.json    # again: embeds films that use the Wikipedia Lead fallback
cd ..

# 5. Evaluate
dotnet run --project CineFind.Eval -- eval/golden.json | tee eval/results/latest.txt

# 6. Run the API (port: see CineFind.Api/Properties/launchSettings.json; 5112 during development)
dotnet run --project CineFind.Api
curl.exe -G "http://localhost:5112/api/search" --data-urlencode "q=a thief enters dreams to plant an idea"
```

For a quick trial add `--Ingest:TargetCount=40` to the ingest command and `--Plots:Limit=20` to `wiki-plots`. If `Ingest:ExtraIdsFile` is already set in `appsettings.json` **(verify)**, the explicit argument is redundant but harmless. PowerShell note: set environment variables with `$env:Name="value"` instead of `Name=value command`.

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

Azure Container Apps (Consumption, Southeast Asia): one app, two containers sharing localhost. `api` (image built by CI, from GHCR) and `ollama` (CPU-only, `embeddinggemma` baked in, private ACR). Database: Neon Free (Postgres 17 + pgvector, Singapore). Free hosts have no GPU, so queries are embedded on CPU (about 0.1 s warm); the eval is identical to GPU (RESULTS 13a-c). The Neon database is a manual snapshot of the local one: data refreshes and schema migrations are not automated.

Pushes to `main` deploy automatically (CI job `deploy`: OIDC login, image update, search smoke test). Runbook and one-time setup: [docs/DEPLOY.md](docs/DEPLOY.md).

Schema changes are applied to Neon with an idempotent EF script (see docs/DEPLOY.md).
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
| `Mode` | `ingest` | Ingest | `ingest`, `wiki-probe`, `wiki-titles`, `wiki-sample`, `wiki-plots`, `wiki-embed`, `extras-build`, `posters` |
| `Eval:Split` | all | Eval | `tune` or `test` |
| `Eval:Diagnose` | `false` | Eval | print true rank/similarity for every miss |
| `Bakeoff:Model`, `Bakeoff:Tag`, `Mode` | none | Bakeoff | profile slug, optional tag override, `embed` or `eval` (env vars) |
| `Ingest:ExtraIdsFile` | none | Ingest | JSON `[{"tmdbId":…,"source":"…"}]` unioned into the discover set |
| `Extras:Counts` | `hi=300,ta=50,te=50,ml=50,kn=50` | Ingest (`extras-build`) | films per original language (the committed set used `hi=500`, D-31) |
| `Extras:ListsDir` | `../data/lists` | Ingest (`extras-build`) | curated CSV lists |
| `Extras:Output` / `Extras:Unresolved` | `../data/extra-ids.json` / `../data/extras-unresolved.txt` | Ingest (`extras-build`) | output files |
| `RateLimit:PermitLimit` | `30` | Api | max requests per window |
| `RateLimit:WindowSeconds` | `60` | Api | rate-limit window length in seconds |
| `Cors:AllowedOrigins` | none | Api | allowed cross-origin origins |
| `HttpsRedirection` | `true` | Api | redirect HTTP requests to HTTPS (off in containers) |
| `Search:IncludeDetails` | `false` | Api | include extra film details in search results (forced on by the API; Eval leaves it off) |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | unset | Api | set to `true` behind a proxy so the rate limiter sees the client IP (set on Azure; effect unverified) |
| `Taste:PopularityWeight` | `0.04` | Api, Eval | small popularity bias for TasteMatch
| `Taste:MaxSeeds` | `4` | Api, Eval | max movies allowed as seeds
| `Taste:Aggregation` | `Centroid` | Api, Eval | `Centroid` or `MaxSim` |
---

## Data model

Three tables (EF Core code-first; vectors via `Pgvector.EntityFrameworkCore` 0.3.0; every `DbContext` must call `UseNpgsql(..., o => o.UseVector())`).

**`Films`** (about 5,900 rows)
`Id`, `TmdbId` (unique), `Title`, `OriginalTitle`, `Year`, `RuntimeMinutes`, `OriginalLanguage`, `VoteAverage`, `VoteCount`, `Tagline`, `Overview`, `Genres[]`, `Keywords[]`, `Directors[]`, `LeadCast[]` (top 8), `PosterPath` (null -> not fetched, "" -> TMDB doesn't have), `Collections[]`, `WikidataId`, `FranchiseId` (null = not fetched, 0 = none), `FranchiseName`, `WikipediaTitle`, `WikipediaFetchedAtUtc`, `DocumentText`, `DocumentHash` (SHA-256 of `DocumentText`), `EmbeddingModel`, `Embedding vector(768)` (HNSW, cosine), `FetchedAtUtc`.

**`FilmChunks`** (about 32k rows): `Id`, `FilmId` (FK, cascade), `Section` (`Lead` or `Plot`), `ChunkIndex`, `Text`, `TextHash`, `EmbeddingModel`, `Embedding vector(768)` (HNSW, cosine). Unique `(FilmId, Section, ChunkIndex)`.

**`FilmArticles`** (about 5,900 rows): `FilmId` (PK/FK), `SourceTitle`, `Text` (full Wikipedia plain text), `FetchedAtUtc`. Stored so new sections can be chunked later with zero network cost. Needed only for re-chunking; chunks carry their own text. Its data is not loaded into the deployed database.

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
| *(default)* `ingest` | TMDB `discover/movie?sort_by=vote_count.desc&include_adult=false&language=en-US` (max 500 pages) until `TargetCount` ids, plus `Ingest:ExtraIdsFile` if set; **rebuild pass** (re-derives every stored film, not just the discover window); then fetch loop: skip films that are fresh (<30 days), embedded and on the same model; otherwise `movie/{id}?append_to_response=credits,keywords,external_ids`, skip empty overviews, upsert, embed in batches of 32. 100 ms between calls; 429/5xx retried with exponential backoff (5 tries). |
| `wiki-probe` | Verifies the Wikimedia token (`userinfo`) and fires N sequential requests to observe latency/429s. |
| `wiki-titles` | Films with `WikidataId` and no `WikipediaTitle`: Wikidata `wbgetentities` (50 ids per call, `sitelinks`, `enwiki`) -> `Film.WikipediaTitle`. Prints coverage (99.7% at last run; ~13 multi-part films have no title). |
| `wiki-sample` | Saves a few articles to `eval/wiki-samples/` for inspection (gitignored). |
| `wiki-plots` | Films with a title and no `WikipediaFetchedAtUtc`, most-voted first: fetch plain-text article (`prop=extracts&explaintext=1&exsectionformat=wiki&redirects=1`), store in `FilmArticles`, extract Lead + Plot, chunk, replace the film's `FilmChunks` (no vectors), stamp the film. Stops cleanly on 429 and resumes next run. 250 ms between requests. |
| `wiki-embed` | Embeds chunks with no vector or a different model, in batches of 32, checking the dimension is 768. |
| `extras-build` | TMDB discover per original language plus optional CSV lists; writes `data/extra-ids.json` and `data/extras-unresolved.txt`. |
| `posters` | One-off backfill via `movie/{id}` for films whose `PosterPath` is NULL; resumable. New and refreshed films get it during normal ingest. |
`franchise` | One-off backfill of TMDB collection ids; resumable.

**Sequence.**
`extras-build` → `ingest` → `wiki-titles` → `wiki-plots` → `wiki-embed` → `ingest` again (Lead fallback).

**PlotExtractor.** Lead = first paragraph of the article. Plot = the first level-2 heading matching, in priority order, `Plot`, `Plot summary`, `Synopsis`, `Premise`, `Story`, `Storyline`, `Summary`, up to the next level-2 heading; sub-headings inside are removed but their text kept. Headings look like `== Plot ==` / `=== Sub ===`; paragraphs are separated by single `\n`.

**Chunker.** Splits into sentences (newline = boundary; "Mr.", "Dr.", "U.S." etc. do not split), packs whole sentences up to 180 words, carries the last sentences (up to 30 words) into the next chunk as overlap, never emits a chunk made only of overlap. Typical film: 1 Lead chunk + 4-5 Plot chunks (5.7 chunks/film at trial; about 32k total).

**Wikimedia access.** Anonymous or fake-contact traffic is rate-limited hard (HTTP 429 after a couple of requests in testing). Use a real contact in the User-Agent (`CineFind/0.1 (<contact>) dotnet`) and the owner-only OAuth token. Requests are sequential. Exact quotas were not published where we could read them; treat the numbers above as measured, not guaranteed.

---

## Search algorithm

`FilmSearchService.SearchAsync(query, limit)`:

1. Embed `Ai:QueryPrefix + query` with the configured model.
2. In one exact (non-indexed) EF query compute, per film: `FilmDistance` (cosine distance to the film vector) and `ChunkDistance` (minimum distance over its Lead/Plot chunks). Mode `Combined` uses `min(FilmDistance, ChunkDistance)`; `FilmOnly` / `ChunksOnly` use one of them.
3. **Pool:** the `PoolSize` (50) nearest films by that distance. *Popularity never decides who enters the pool.*
4. **Rerank** the pool in memory: `score = (1 - distance) + w * log10(max(VoteCount, 1))` (`Reranker`, a pure function).
5. Return the top `limit` as `SearchHit`: `TmdbId`, `Title`, `Year`, `Score` (boosted) and `Similarity` (raw cosine), plus, when `Search:IncludeDetails` is on (the API forces it), genres, directors, overview, `PosterPath`, `WikipediaTitle` and the best-matching Lead/Plot chunk (`MatchedSection`, `MatchedExcerpt`).

Why exact scans: at ~5.9k films and ~32k chunks they take milliseconds locally (about 0.22 s warm on Neon Free), and approximate (HNSW) search measurably lost recall in testing (default `hnsw.ef_search` is 40). The HNSW indexes exist but the Combined query does not use them. Revisit if the corpus grows by an order of magnitude (ANN candidate generation, then exact rerank).

`Score` includes the popularity boost and is not a cosine; use `Similarity` for any threshold. No "I don't know" threshold is calibrated yet.

Only films and chunks whose `EmbeddingModel` equals `Ai:EmbeddingModel` are scanned.

---

## API

**Search**

`CineFind.Api` (controllers). Registers `CineFindDbContext`, the Ollama embedder (`IEmbeddingGenerator<string, Embedding<float>>`), `IFilmSearchService` and the `Search`/`Ai` options.

```
GET /api/search?q=<text>&limit=<1-20, default 5>        (q required, max 500 chars)
200 [ { tmdbId, title, year, score, similarity, genres[], directors[], posterPath, overview, wikipediaTitle, matchedSection, matchedExcerpt } ]
400 application/problem+json (validation)  429 (rate limit, Retry-After)  503 (Ollama/DB unavailable)  500
GET /health   liveness only (needs neither the DB nor Ollama)
```
Rate limit: fixed window per client IP (default 30 requests per 60 s). Logs carry result count and latency only, never the query text.

**TasteMatch**

```
GET /api/taste?ids=<1-4 tmdb ids>&limit=<1-20, default 10>&excludeFranchise=<default true>
200 [ { tmdbId, title, year, score, similarity, genres[], directors[], posterPath, overview, wikipediaTitle, becauseTmdbId, becauseTitle, sharedGenres[], sharedDirectors[], sharedKeywords[] } ]
400 (bad/unknown ids)  422 (seeds cancel out)
GET /api/films/lookup?title=<text>&limit=<1-15, default 8>   (embedded films only, for the seed picker)
GET /api/films?ids=<1-4 tmdb ids> -> [ { tmdbId, title, year, posterPath } ]
```



---

## Front end

`wwwroot/index.html` is a static page (no build step) served by the API: search box, example queries, result cards (poster, title/year, genres, director, collapsed matched excerpt with a Wikipedia source link and CC BY-SA note), loading/empty/error states, hash routing, light/dark theme, and extension points (`VIEWS`, `CARD_ACTIONS`, `api`). The query lives in the URL hash, so it never reaches server logs. A credits view carries the TMDB notice and logo (`wwwroot/img/tmdb-logo.svg`) and the Wikipedia/Wikidata attribution. Posters are hotlinked from TMDB's image CDN, never stored or proxied.

`Taste` tab allows searching of a film against #/taste?ids= and retuns film with popularity-weighted semantically closer films.

---

## Evaluation

`eval/golden.json`: JSON array of `{ "query", "expected": "Title (Year)", "type", "split"? }`.
- `expected` must match the database title exactly (TMDB spelling, e.g. `WALL·E (2008)`). A **label guard** aborts the run and lists any label not in the database.
- `type`: `plot` (events/premise), `vibe` (mood/themes), `detail` (a scene/ending/object), `meta` (contains year/actor/director/etc.). The v2 mix was about 90 plot, 17 vibe, 7 detail, 6 meta; v3 adds 25 Indian-cinema queries across the types. Count the current mix with `grep -o '"type": *"[a-z]*"' eval/golden.json | sort | uniq -c`.
- `split`: `test` = blind queries (only the summary numbers may be looked at while tuning); anything else is `tune`. Currently 100 `tune` / 45 `test`.
- **Fame bucket** is derived from the database, not hand-tagged: rank by `VoteCount`: top 500 = `1-famous`, 501-2000 = `2-mid`, rest = `3-obscure` (still fairly well-known: the corpus is built from the top 5,000 plus curated lists).

Metrics: top-1/5/10, recall@50 (found anywhere in the first 50 results), MRR@10 (1/rank within top 10, else 0). Printed overall, excluding `meta`, and by type/fame/split with counts (N is small: one query = 0.7 points overall, far more in small buckets). **Differences under about 3-5 points are noise.**

Run: `dotnet run --project CineFind.Eval -- eval/golden.json`. `Eval__Split=test` restricts to a split; `Eval__Diagnose=true` prints, for each miss, the expected film's true rank, chunk count, article title and similarity gap. The mode/weight matrix is hard-coded in `CineFind.Eval/Program.cs`. Invariant: with `PoolSize` equal to the evaluated K (50), recall@50 must be identical across weights within a mode; a difference means the pool is not fixed.

Rules that protect the numbers: never edit `golden.json` to fit the system; write new queries from memory without reading the film's TMDB/Wikipedia text; label every new query with `type` and `split`; log every experiment in `eval/RESULTS.md`.

Taste eval: Eval__Task=taste dotnet run --project CineFind.Eval -- eval/taste-golden.json. A sanity check against a popularity baseline, not a tuning target (D-46)

---

## Embedding-model bake-off

`CineFind.Bakeoff` embeds every chunk and film document with a candidate model into its own `bk_<slug>_chunks` / `bk_<slug>_films` tables (raw SQL; production tables untouched) and runs the Combined evaluation (w=0). Profiles (slug, tag, dims, document prefix, query prefix) are defined at the top of `Program.cs`.

```bash
Mode=embed Bakeoff__Model=nomic dotnet run --project CineFind.Bakeoff
Mode=eval  Bakeoff__Model=nomic dotnet run --project CineFind.Bakeoff
```

Results (golden v2, 120 queries, Combined, w=0, Ollama in Docker, RTX 3060):

| model | dims | top-1 | top-5 | recall@50 | MRR@10 | test MRR | score spread top1-top50 | embed/s |
|---|---|---|---|---|---|---|---|---|
| nomic-embed-text | 768 | 60.8 | 82.5 | 93.3 | 0.694 | 0.702 | 0.073 | 61 |
| bge-m3 | 1024 | 58.3 | 78.3 | 90.8 | 0.671 | 0.733 | 0.095 | 32 |
| qwen3-embedding:0.6b | 1024 | 66.7 | 83.3 | 98.3 | 0.738 | 0.745 | 0.143 | 34 |
| mxbai-embed-large | 1024 | 70.8 | 90.0 | 97.5 | 0.789 | 0.785 | 0.127 | 34 |
| **embeddinggemma** | 768 | **78.3** | **95.0** | 97.5 | **0.852** | **0.855** | 0.172 | 41 |

Caveats: per-model prefixes came from third-party docs and may handicap some candidates; the nomic row reproduces the production number exactly (harness check). The model digest used in production (`85462619ee72`, Ollama 0.40.12) is recorded in `RESULTS.md`. embeddinggemma has the same 768 dimensions as the schema, so switching needed no migration. A model with different dimensions requires a migration and changing `ExpectedDims` (hard-coded to 768 in the runners).

---

## Testing

`dotnet test` (xUnit). Unit: `PlotExtractorTests`, `ChunkerTests`, `DocumentBuilderTests`, `RerankerTests`, `IngestRulesTests`, `GoldenSetTests` (also validates `eval/golden.json`: shape, type, split, duplicates). API: `SearchApiTests` (`WebApplicationFactory`, fake `IFilmSearchService`). Integration: `SearchIntegrationTests` starts `pgvector/pgvector:pg17` via Testcontainers, applies the real migrations, seeds vectors at known angles from a fixed query vector and checks the exact-scan ordering, pool fixing (popularity cannot change pool membership), rerank, model and section filters. Container tests need Docker and are skipped without it (laptop); run on the desktop with Docker Desktop running. Fixtures are hand-written: never commit real Wikipedia text.

**CI/CD:** `.github/workflows/ci.yml` runs on push/PR to `main`.
- Job `test` builds and runs the whole suite on `ubuntu-latest` (Testcontainers uses the runner's Docker) and fails if any test is skipped.
- Job `docker` builds the image, smoke-tests `/health`, and on push to `main` pushes `ghcr.io/<owner>/<repo>:sha-<short>` and `:latest`.
- Job `deploy` (push to `main` only) logs in to Azure with OIDC, updates the api container image to the sha tag just pushed, and smoke-tests a search (D-44).
- The GPU eval is not part of CI: run it locally and record results in `RESULTS.md`.

Still missing: `PlotExtractor`/`Chunker` heading edge cases from the no-plot films.

---

## Operational notes and gotchas

- **Pin everything to 10.x.** EF Core 11 exists on NuGet; an unpinned `dotnet add package` pulls it and breaks the build (`NU1202`, "Method not found"). Use `--version 10.0.0` (or a 10.x), keep `dotnet-ef` at 10.0.0, `Pgvector.EntityFrameworkCore` at 0.3.0.
- `UseVector()` is required on every DbContext/NpgsqlDataSource.
- **Any change to `DocumentBuilder`, the prefixes or the model needs a re-embed.** Ingest's rebuild pass handles film vectors; `wiki-embed` handles chunks (it re-embeds rows whose `EmbeddingModel` differs). Then run the full eval.
- Hashes must not depend on the OS: use `\n`, never `AppendLine`.
- Windows: Git Bash and PowerShell differ (env-var syntax, multi-source `mv`). Postgres is exposed on host port **5433** to avoid clashes.
- Wikimedia 429s: real contact + token; stop and resume later.
- Never commit secrets. `.env*` and user-secrets stay local. Never paste real tokens or connection strings into chats. Database dumps contain Wikipedia text and are gitignored.
- EF logs every SQL command at Info; Ingest filters `Microsoft.EntityFrameworkCore.Database.Command` to Warning.
- TMDB titles differ from common spellings (`WALL·E`, `Harry Potter and the Philosopher's Stone`); copy labels from the database.
- Eval numbers are only comparable within the same golden-set version, the same pool mode (exact vs approximate) and the same model/prefix.
- Deployment gotchas (Azure ingress setting, Git Bash path rewriting, secret revisions, Npgsql connection-string format, OIDC subject format) are in [docs/DEPLOY.md](docs/DEPLOY.md).

## Known limitations

- Corpus is about 5,900 films: the top 5,000 TMDB films by vote count plus about 700 Indian-cinema films and the AFI 100 and BFI 250 lists. "Obscure" here is relative; truly obscure films are absent.
- 23 films have no Plot section (documentaries, reunions, anthologies) and ~13 have no English article; they rely on TMDB text and the Lead chunk.
- Scene-level (`detail`) queries are weak (plot summaries rarely contain them). Queries with a large vocabulary gap ("alien on a farm" vs "Kal-El in Kansas") can miss.
- Indian-cinema queries rank lower than English-language ones; the cause (language, popularity weight, query specificity) is not separated yet.
- No abstention ("I don't know") yet; no auth.
- Duplicate `Title (Year)` pairs exist in the corpus; label matching uses the first by vote count.
- Films with no English overview and no Wikipedia Lead stay unembedded and are invisible to search. The Lead fallback for films with no English overview has not been exercised end to end.
- Rows that left the top-5,000 window are not refreshed from TMDB.
- The live demo runs on free tiers and may be unavailable: the first request after idle is slow, Neon Free is 1 GB, and the Azure free account's credit lapses 30 days after creation (the deployment relies on always-free grants). Per-IP rate limiting behind the Azure ingress depends on forwarded headers (unverified). The deployed database is a snapshot: refreshes and migrations are manual.

## Roadmap

v1 is live; remaining: 8.7 documentation polish. v2: FindSimilar, TasteMatch (Letterboxd/IMDb CSV taste profiles), LLM filter extraction ("mood finder", `qwen3:8b`), cited Q&A with spoiler-safe mode.

## Licensing and attribution

- **Code:** MIT (see [LICENSE](LICENSE)). Data and models keep their own terms, below.
- **TMDB:** "This product uses the TMDB API but is not endorsed or certified by TMDB." plus the TMDB logo must appear in an About/Credits page. Data must be refreshed (a third-party summary of the terms says within six months; re-check the current terms). Use is retrieval only, not model training.
- **Wikipedia text** (Lead/Plot chunks, stored articles) is CC BY-SA 4.0: attribute with a link to the source article wherever an excerpt is shown, and do not commit article text.
- **`embeddinggemma`** is used under the Gemma Terms of Use. The deployed Ollama image contains the model weights and is kept in a private registry.
- **IMDb datasets** (if used for list building): personal, non-commercial use only; do not scrape.
- Do not use scraped reviews, scripts or subtitles.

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
- 2026-12-14: Phase 8.7 (tag `phase8-7`): MIT LICENSE; README refreshed (headline results on golden v3, full data sequence in Quick start, Deployment and Front end sections, CI/CD, licensing of data and models). The migration bundle from the 8.5 plan was not built: schema changes are applied with `dotnet ef database update --connection` (untested, see DEPLOY.md).
- 2026-12-15: Phase 8.7b (tag phase8-7): SVG-logos added in `docs\img`. README updated to display logo. Front-end fully redesigned for a sleek, modern, minimalistic look with the new logos.
- 2026-12-16: Phase 9a (tag phase9a): TasteMatch API (/api/taste, /api/films/lookup), Films.FranchiseId/FranchiseName + migration, --Mode=franchise backfill, franchise-aware exclusion; D-45.
- 2026-12-17: Phase 9b (tag phase9b): taste eval (25 seed sets, label guard, popularity baseline, centroid vs MaxSim matrix), Taste:Aggregation option, Taste:PopularityWeight default 0.04; D-46, RESULTS 14a.
- 2026-12-17: Phase 9c (tag phase9c): Taste view (seed picker, live recommendations, shareable links, "Add to taste" on cards), GET /api/films?ids=; D-47.
- 2026-12-20: Phase 9e (tag phase9e): Taste live (Neon migrated with an idempotent script, franchise data copied from the local DB); D-48.