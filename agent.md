# agent.md: instructions for AI coding agents working on CineFind

Read this file, then `README.md` (what exists and how to run it), then `docs/DECISIONS.md` (why). Do not re-litigate settled decisions without new evidence; if you have evidence, add a new decision entry instead of silently changing behavior.

## 1. Project in one paragraph

CineFind is a semantic film search service ("what's that movie?"): .NET 10 Web API + PostgreSQL/pgvector + embeddings from Ollama (`embeddinggemma`, 768-d). About 5,039 TMDB films, each with a film-level vector and about 5.4 Wikipedia Lead/Plot chunk vectors (27.4k chunks). Search = exact cosine scan, `min(film distance, best chunk distance)`, fixed pool of 50, then rerank by `(1 - distance) + 0.04 * log10(votes)`. Evaluated on a 120-query golden set: top-1 85.8%, top-5 95.8%, recall@50 97.5%, MRR@10 0.902 (test split 0.893). The retrieval core is done. What remains is productizing it (v1) and extending it (v2).

## 2. The person you are working with

Kzz, final-year CS student. Strong in MERN/Next.js/TypeScript; learned C#/.NET through two projects; this is a portfolio project meant to be hireable-looking, with about 1 hour per day available. Working preferences, which override your defaults:

- **Concise, targeted answers.** No syntax lectures; he knows C#, OOP, collections, async, EF Core basics, REST, JWT, SignalR, Docker, GitHub Actions at a working level.

- **Syntax-level or repetitive code: just write it, complete and paste-ready** (DTOs, controllers, compose files, CI YAML, HTML/JS front-end, test boilerplate). **For genuinely new concepts** (embeddings, retrieval, evaluation, reranking, LLM-driven features): write the core logic, then explain the code.

- **Ask at most one question at a time; state assumptions and proceed.**

- **Verify before instructing.** Versions, package names, free tiers, rate limits, model tags, terms of service and API behavior change quickly; search or read current docs instead of answering from memory, and say when something is an estimate or unverified. He dislikes wasted rounds from steps that could have been checked.

- He pastes errors and logs: find the root cause from them rather than guessing. When he reports numbers, interpret them honestly, including when they contradict a previous recommendation.

- Windows desktop (RTX 3060 12 GB, Docker Desktop, Ollama in a container) and a laptop (code + unit tests only). He uses Git Bash and PowerShell; give commands in Git Bash syntax and mention PowerShell differences when they matter.

- **Never ask for, accept or echo secrets** (TMDB token, Wikimedia token, connection strings). They live in `dotnet user-secrets` / environment variables / CI secrets.

## 3. Hard constraints

1. **Free or near-free** infrastructure only. No paid services; no Azure signup (the 30-day credit clock is reserved for a later project). An Azure free account exists (created Dec 2026); its $200 credit lapses after 30 days. Stay inside always-free grants and never put the DB string in chat or files.

2. **No model training or fine-tuning**, no large embedding models (keep to small/medium models runnable on 12 GB; embeddinggemma is the choice).

3. **Pin packages to 10.x** (`Microsoft.EntityFrameworkCore*`, `Npgsql.EntityFrameworkCore.PostgreSQL`, `dotnet-ef` 10.0.0, `Pgvector.EntityFrameworkCore` 0.3.0). EF Core 11 is on NuGet and breaks the build. Never run an unpinned `dotnet add package`. Stay on .NET 10 (`global.json` pinning the SDK is recommended).

4. **Embedding dimension is 768** (`vector(768)`, `ExpectedDims` hard-coded in the runners). Another dimension means a migration and code changes; do not do it casually.

5. **Licensing:** TMDB attribution notice + logo on a credits page; Wikipedia text is CC BY-SA (link the source article wherever excerpts appear; never commit article text; `eval/wiki-samples/` stays gitignored); no scraped reviews/scripts/subtitles; IMDb datasets only for personal non-commercial list building; check Letterboxd terms before touching it.

6. **Wikimedia etiquette:** real contact in the User-Agent, owner-only OAuth token, sequential requests, stop on 429.

7. **Use `docker exec` git bash syntax to query the psql DB** so that the user can directly copy and paste in the bash terminal.

8. **Test packages are pinned too**: `Testcontainers.PostgreSql` 4.17.0, `Microsoft.AspNetCore.Mvc.Testing` 10.x. Container images go in the builder constructor.

## 4. Invariants: do not break these

- `DocumentBuilder` output is prefix-free, title/year-free, uses `\n` only (never `AppendLine`). Prefixes are applied at embed/query time from `AiOptions`.

- **Any change to `DocumentBuilder`, prefixes, chunking or the embedding model requires re-embedding** (`dotnet run` in Ingest for film vectors via the rebuild pass; `--Mode=wiki-embed` for chunks; re-chunk via `FilmArticles`, no network) and then a full eval run.

- Every `DbContext`/`NpgsqlDataSource` calls `UseVector()`.

- **Search pool is fixed before popularity is applied.** Popularity may only reorder the pool. recall@50 must be constant across weights when `PoolSize` equals the evaluated K.
- The rerank formula lives in `Reranker` (pure); the pool is chosen in SQL by distance only. Do not inline popularity into the pool query. The invariant is guarded by `RerankerTests` and `SearchIntegrationTests`; a red test means the invariant broke, not that the test is outdated.

- The production search query is an **exact scan**. Do not "optimize" it into an HNSW (ANN) query without re-running the eval and recording the recall change (default `hnsw.ef_search` 40 lost real recall).

- `SearchHit.Score` currently includes the popularity boost; do not use it as a similarity threshold. Add a raw `Similarity` first.

- Ingestion stays idempotent and resumable; long jobs must handle Ctrl+C and 429 without losing finished work.

- Do not edit `eval/golden.json` to make results look better. Fix labels only when provably wrong (verify against the film's Wikipedia lead); never move queries between `tune` and `test` after seeing results.

- Search scans only rows whose EmbeddingModel equals Ai:EmbeddingModel (films and chunks)." and "The ingest rebuild pass covers every stored film, not only the discover window.

- Eval must leave Search:IncludeDetails off; the API forces it on in Program.cs. Never log query text; keep Microsoft.AspNetCore.Hosting.Diagnostics at Warning (its request log includes the query string)

- Never print search results or user query text in CI logs; the deploy smoke test prints only the HTTP status.

## 5. Eval discipline (every retrieval change)

1. Run `dotnet run --project CineFind.Eval -- eval/golden.json | tee eval/results/<id>-<name>.txt` from the repo root before and after the change.

2. Check: label guard passes; recall@50 invariant holds; compare **tune and test** separately; look at the by-fame and by-type tables, not just overall MRR (a past "improvement" collapsed on the test split and on obscure films).

3. N is small: treat differences under about 3-5 points as noise; prefer the simpler option when equal.

4. Append a row to `eval/RESULTS.md` and, for any decision, an entry to `docs/DECISIONS.md`. Record the model digest (`ollama show embeddinggemma`).

5. New golden queries: written from memory without reading the film's TMDB/Wikipedia text, tagged `type` (plot/vibe/detail/meta) and `split`, each verified to describe the film accurately and distinctively. Keep at least ~10 each of `meta` and `detail`.

## 6. Commands

```bash

docker compose up -d                                              # Postgres + pgvector (host 5433)

docker exec ollama ollama pull embeddinggemma

dotnet build ; dotnet test

dotnet ef migrations add <Name> -p CineFind.Core -s CineFind.Api  # desktop only; EF tools 10.0.0

dotnet ef database update      -p CineFind.Core -s CineFind.Api

cd CineFind.Ingest

dotnet run                                    # TMDB ingest + film vectors (add: -- --Ingest:TargetCount=40 for a trial)

dotnet run -- --Mode=wiki-titles

dotnet run -- --Mode=wiki-plots               # add: --Plots:Limit=20 for a trial

dotnet run -- --Mode=wiki-embed

dotnet run -- --Mode=posters   # one-off poster backfill

cd ..

dotnet run --project CineFind.Eval -- eval/golden.json            # Eval__Split=tune|test, Eval__Diagnose=true

Mode=embed Bakeoff__Model=<slug> dotnet run --project CineFind.Bakeoff   # then Mode=eval

dotnet run --project CineFind.Api

docker compose --profile app up -d --build   # API + Postgres; Ollama on the host

```

`dotnet test`   # container tests skip without Docker; desktop: `dotnet test --filter "FullyQualifiedName~SearchIntegrationTests"`.

Unit tests run on the laptop (no GPU/DB needed). Everything that touches Postgres or Ollama needs the desktop.

## 7. Conventions

- Layout and style follow the existing code: controllers + services + DTOs, services depend on interfaces, `DbContext` used directly (no repository layer), entities never returned from the API, config via `IConfiguration`/options classes, secrets via user-secrets.

- Tests: xUnit; fakes for `IEmbeddingGenerator`/`IFilmSearchService`; hand-written fixtures only; container tests use [DockerFact]/[DockerTheory]; `golden.json` is linked into the test output and validated by `GoldenSetTests`, so any `golden.json` edit must keep `dotnet test` green.

- Commit messages: `Phase <n><letter>: <what and why>` or `<area>: <what>`; tag meaningful milestones (`phase5c`, `exp8-bakeoff`, `golden-v2`).

- Write complete files when asked for a file; keep reply text short; no postambles.

- Update `README.md` (what exists), `docs/DECISIONS.md` (why), `eval/RESULTS.md` (numbers) in the same change that alters behavior. These are append-friendly: add to Changelog / new decision entries / new result rows.

## 8. v1 backlog (to get live), in suggested order

**8.1 Corpus increment (DONE).** Plan in DECISIONS D-26. Implement `Ingest:ExtraIdsFile` (JSON list of TMDB ids with a source label) merged into the discover set before the fetch loop, so existing steps run unchanged. Sources: TMDB `discover/movie` with `with_original_language` in `hi, ta, te, ml, kn` sorted by vote count (top 250-500 combined); IMDb Top 100, AFI 100, BFI 250 resolved via TMDB `/find` (IMDb ids) or `/search/movie` (title+year) with an **unresolved-titles report** for manual fixing; Letterboxd 500 only if terms allow. Consider a `Collections string[]` column (migration) so results can be filtered by collection later. **Watch:** Curated films with an empty English overview are kept; `DocumentBuilder.Build(film, lead)` uses the Wikipedia Lead and returns `""` if there is none. A second ingest run after wiki-plots embeds them. 

**8.2 Tests (DONE, tag phase8-2)** `DocumentBuilder` (empty fields, caps, reception tiers at 5.5/6.5/7.3/8.0, no `\r`), extract the rerank formula into a pure function and test it, ingest decision logic (skip/re-embed rules) extracted from `IngestRunner`, golden-label validation, `PlotExtractor`/`Chunker` additions (heading edge cases from the 23 no-plot films), API tests with `WebApplicationFactory` and a fake embedder, one integration test with a `pgvector/pgvector:pg17` container and deterministic fake vectors (checks the exact-scan query, pool fixing and rerank). *Done when:* `dotnet test` is green locally and in CI; retrieval logic has tests that fail if the pool-fixing invariant is broken. Open: PlotExtractor/Chunker heading edge cases (no-plot films); run suite in CI (8.5).

**8.3 API hardening (DONE except forwarded headers -> 8.6)** `GET /health`; global exception handler (`IExceptionHandler`, ProblemDetails); CORS from config; built-in rate limiter on `/api/search`; request validation; logging of latency and result counts (no query storage unless disclosed); register `Configure<SearchOptions>` and `Configure<AiOptions>` (verify); set `PopularityWeight` default to 0.04 in code and config; extend the response: `Similarity` (raw cosine), `Genres`, `Directors`, `Overview`, `MatchedSection`, `MatchedExcerpt` (best-matching chunk text) and `WikipediaTitle` for the source link, and `PosterPath` if stored (needs a column and a migration; follow TMDB image terms). Multi-stage non-root Dockerfile for the API (config via environment variables, e.g. `Ai__OllamaUrl`, `ConnectionStrings__Default`). Add a root `docker-compose` profile that runs API + Postgres with Ollama on the host (`host.docker.internal`). 

**8.4 Front-end (DONE).** One static `index.html` (no build step; vanilla JS, or a CDN library pinned to an exact version) served from the API (`wwwroot` + `UseDefaultFiles`/`UseStaticFiles`). A search box, example queries, result cards (poster if available, title/year, genres, director, matched excerpt with a link to the Wikipedia source and CC BY-SA note), loading/empty/error states, responsive and light/dark, a credits view with the TMDB notice + logo and Wikipedia attribution. No API keys in the page.

**8.5 CI/CD (DONE). build, test, docker, GHCR push, deploy job; see D-42, D-44.** Jobs: restore+build+test; integration job with a `pgvector/pgvector:pg17` service container (fake embedder; no GPU on runners); docker build; deploy only on `main`. **Verify and pin current action versions** (an earlier plan used `actions/checkout@v6` and `actions/setup-dotnet@v5` because v4 ran on Node 20, which GitHub removed from runners in Sept 2026). The GPU eval is **not** part of CI: run it locally and record results in `RESULTS.md`. EF migrations at deploy time via a migration bundle (needs `dotnet restore` first and `--force` on a fresh runner; placeholder config values may be needed because EF tooling builds the host).

**8.6 Deployment (DONE; automatic via D-44).** The API must embed each query. Database: hosted Postgres with pgvector. Estimated sizes: chunk vectors ~27.4k x 768 x 4 B (about 85 MB) + film vectors + chunk text; `FilmArticles` holds raw articles (up to a few hundred MB) and is only needed for re-chunking, so **exclude it from the deployed database** (or load only `Films` and `FilmChunks`). Record the choice as a decision entry. Decided in D-43; runbook in docs/DEPLOY.md

**8.7 Documentation and credits.** Keep README/DECISIONS/RESULTS current; add a LICENSE; credits page text per section 3.5; a short architecture note in the README for the front-end and deployment once they exist; an eval table in the README.

**Definition of done for v1:** a public (or tunnelled) URL where a stranger can type a description and get results with excerpts and attribution; `docker compose` one-command local run; tests green in CI; README with eval table and setup that works from a clean clone; credits page live; corpus increment done and evaluated.

## 9. v2 backlog (do not start before v1 is live)

- **FindSimilar:** from a TMDB id, use the film vector (or the centroid of its Lead/Plot chunks), nearest films excluding itself and optionally its franchise/remakes, optional popularity damping. Needs its own small golden set (known similar pairs) and a metric.

- **TasteMatch:** accept a Letterboxd or IMDb ratings CSV export; resolve rows to TMDB ids (title+year against `Films`; IMDb ids via TMDB `/find`); build a taste vector as a rating-weighted mean of film vectors (positives minus negatives, centered on the user's mean rating); recommend unseen films; explain recommendations from retrieved text. Process uploads ephemerally and say so; do not persist user data without explicit consent. Evaluate with held-out ratings.

- **Mood finder:** LLM (`qwen3:8b` via Ollama) extracts structured filters (year, runtime, genre, language, cast/director names) as validated JSON; retrieval runs under those filters (exact scan handles filters well); cast/director matched by keyword search (embeddings are weak at names); explanations use only retrieved text; never return a film that is not in the database.

- **Cited Q&A + spoiler-safe mode:** chunk the other Wikipedia sections from `FilmArticles` (no network), keep them in separate section-filtered searches, answer only from retrieved text with the section and article cited; spoiler-safe = exclude `Plot`; refuse when retrieval is weak (needs the raw-cosine threshold).

- Other ideas: abstention ("I don't know") calibration, hybrid full-text search, query rewriting/LLM reranking if the eval shows a need, Wikidata awards phrase, TMDB refresh job (`BackgroundService`).

## 10. Known pitfalls (learned the hard way)

- EF Core version mixing (see 3.3); `dotnet-ef` must be 10.x.

- A fake or missing Wikimedia contact leads to instant 429s.

- Windows line endings change hashes and embedded text.

- The first experiment "did nothing" because the freshness check preceded document building; the rebuild pass exists for this.

- Comparing exact-scan results with HNSW results looks like an experimental effect; it is an index artifact.

- Tuning a parameter on a famous-heavy set fails on blind/obscure queries; always read the test split and fame buckets.

- LLM-written golden queries invented plots; verify every label-query pair.

- TMDB titles differ from common spellings; copy labels from the database; duplicates of `Title (Year)` exist.

- The `.NET 10` Web API template ships no Swagger UI by default.

- A rebuild pass limited to the discover window left rows on an old model; search must filter by EmbeddingModel." and "A film with Embedding IS NULL is invisible to search even if its chunks are embedded.

- Parameterless Testcontainers module builders are obsolete; xUnit 2.9.3 has no runtime skip, so use `DockerFact`.

- A default interface method that throws hides missing implementations; keep interfaces abstract.

- Official aspnet images have no curl and listen on 8080. A default-on HTTPS redirect warns in HTTP-only containers.

- New TMDB-derived columns need a backfill mode: the 30-day fresh-skip means normal ingest does not refetch existing rows.

- Container Apps ingress needs allowInsecure: false in the YAML.

- Git Bash rewrites Azure IDs unless MSYS_NO_PATHCONV=1.

- Secret changes need a new revision (--revision-suffix).

- The Npgsql string must be key=value; a bad one gives a plain 500.

- The stock ollama/ollama image is 3.88 GB because of GPU backends: use deploy/ollama/Dockerfile.

- A new managed identity needs about 60 s before role assignment.

- Azure federated-credential subjects must use the numeric-ID form (repo:owner@id/repo@id:environment:production); copy it from the AADSTS700213 error.

## 11. Facts that may be stale: verify before relying on them

Wikimedia rate limits and token procedure; TMDB terms (attribution text, refresh window, image usage); Ollama model tags (`embeddinggemma` vs newer names) and prefix formats; Neon (or other host) pgvector support and size limits; GitHub Actions versions and Node runtime support; Letterboxd terms; whether embeddinggemma is adequate for Hindi/Urdu/Roman-script queries; the `Search`/`Ai` options being registered in the API.

Azure free-grant sizes and ACR Standard being free, Neon Free limits, the Container Apps scale-down cool-down.

## 12. Handoff protocol

At the end of a work session: summarise what changed and what is unverified; update README Changelog, DECISIONS (new entries) and RESULTS (new rows); list exact commands the owner must run on the desktop (migrations, ingestion, re-embedding, eval) and what output to paste back. If you could not run something, say so; do not claim results you did not see.