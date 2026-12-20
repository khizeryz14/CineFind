# CineFind decision log

Append-only. Each entry: **what was decided**, **why/evidence**, **status**. New decisions go at the bottom of their section or in a new section; superseded decisions are marked `SUPERSEDED by D-nn`, never deleted. Numbers come from `eval/RESULTS.md` and raw outputs in `eval/results/`.

Period covered: Oct-Dec 2026 (Phases 0-5, embedding bake-off, golden set v2).

## 0. Context and constraints

- Owner: final-year CS student (MERN/Next.js background, learned .NET through two earlier projects: an expense API and a deployed fitness-tracker API). Goal: a portfolio-grade project with AI (embeddings, RAG-style retrieval, evaluation) on .NET. Time-boxed to about 1 hour/day.
- **Free or near-free only.** No Azure spend now (a regular Azure free account starts a 30-day credit clock; reserved for a later flagship project).
- Hardware: desktop with RTX 3060 12 GB (model serving, Docker); laptop for coding/tests. Windows; Git Bash and PowerShell.
- Out of scope: model training/fine-tuning, agents, multi-user auth (v1), scraped review text, large embedding models. Target users for testing are South Asian, so Indian cinema matters.

## 1. Platform and architecture

**D-01 .NET 10, not 11.** .NET 10 is LTS (supported to Nov 2028); .NET 11 (released 10 Nov 2026) is STS and ships behavior changes (e.g. OpenAPI 3.2 by default). Also an existing EF Core 10 / Npgsql 10 stack. *Status: active.*

**D-02 Pin all EF-related packages to 10.x.** Unpinned installs resolved EF Core 11 (`NU1202`; "Method not found" at design time from mixed 9/10/11 assemblies; `dotnet-ef` 11 vs 10). Fixed by `--version 10.0.0` for `Microsoft.EntityFrameworkCore*`, `Npgsql.EntityFrameworkCore.PostgreSQL`, and `dotnet-ef 10.0.0`; `Pgvector.EntityFrameworkCore` 0.3.0 (supports EF 9/10). *Active; never run an unpinned `dotnet add package`.*

**D-03 Ollama in Docker (GPU) with `Microsoft.Extensions.AI` + OllamaSharp.** Code depends on `IEmbeddingGenerator<string, Embedding<float>>`, so provider is a config choice. Ollama is *not* in docker-compose (GPU passthrough is machine-specific); apps call it by URL. *Active.*

**D-04 PostgreSQL + pgvector** (`pgvector/pgvector:pg17`, host port 5433). `vector(768)` columns with HNSW cosine indexes. *Active.* The indexes exist but the production query does not use them (see D-18).

**D-05 Solution layout:** `CineFind.Core` (entities, DbContext, builders, search) shared by `Api`, `Ingest`, `Eval`, `Bakeoff`, `Tests`; consoles for jobs. The search service was moved into Core so Eval measures the production code path. *Active.*

## 2. Data

**D-06 Corpus = top 5,000 TMDB films by vote count** (`discover/movie?sort_by=vote_count.desc&language=en-US`, 500-page cap = 10,000 max). Vote count is stable; TMDB `popularity` is recency-driven. Films with an empty English overview are skipped. Actual: 5,039 rows (the ranking shifted slightly between runs). *Active; to be extended by a curated set (D-26).*

**D-07 Idempotent, resumable ingestion.** Per film: `DocumentHash` (SHA-256), `EmbeddingModel`, `FetchedAtUtc` (30-day refresh because TMDB terms require refreshed data). A **rebuild pass** re-derives all documents from stored fields with no network and re-embeds on hash/model change. *Why:* the freshness check alone skipped films whose `DocumentBuilder` output had changed (first experiment appeared to do nothing). *Active.*

**D-08 Film-level text excludes title and year.** Experiment 01 (60 queries, exact pool): title first MRR 0.435 / recall 76.7; title last 0.483 / 76.7; none 0.504 / 83.3. Title words dominated vectors ("hitman" -> *Hit Man*, "28 days" -> *28 Weeks Later*). Title/year stay in columns for display, filters and future lexical search. *Active.*

**D-09 Ratings enter text as a phrase, not a number.** Embedding models handle words better than digits. Tiers on `VoteAverage`: >=8.0 classic, >=7.3 acclaimed, >=6.5 well received, >=5.5 mixed, else poorly received. Tiers are untuned guesses; numeric values remain columns. Awards are planned from Wikidata (CC0), not TMDB (has none). *Active; awards pending.*

**D-10 Wikipedia is the second text source, joined by Wikidata id.** TMDB's `external_ids.wikidata_id` is stored at ingest; `wbgetentities` (50 ids/call) maps it to the English article title. Coverage 5,026/5,039 (99.7%); the rest are multi-part films sharing one article. *Why:* TMDB overviews are short blurbs that omit what people remember (Die Hard's overview never mentions New York, Germans or Christmas; Star Wars' never mentions a farm boy or a rebellion), which capped first-stage recall at 83.3% with 10 of 60 queries missing the top 50. *Active.*

**D-11 Store raw article text (`FilmArticles`).** "Fetch once, interpret many": re-chunking or adding sections costs minutes of local compute instead of ~5,000 rate-limited requests. Measured average 53 kB/article on the 20 most-voted films (so <= ~265 MB for 5k as a ceiling estimate). Needed only for re-chunking: exclude from any size-constrained deployed database. *Active.*

**D-12 Wikimedia access: real contact in User-Agent + owner-only OAuth2 token, sequential requests.** A fake contact (`you@example.com`) with anonymous access returned HTTP 429 after two requests; with the token, 30 sequential probes succeeded (~1 s each, no 429). Stop-and-resume on 429 (exception carries `Retry-After`). Full fetch of 5,026 films completed (~1.25 s/film). Exact quotas were not available to read. *Active.*

**D-13 Only Lead and Plot are searched.** Lead = first paragraph (contains the human-readable premise, often director/stars); Plot = "Plot" or synonyms. Other sections (Production, Reception, Cast) are deferred to cited Q&A and kept out of identification search to avoid polluting it. 23 of 5,026 articles have no Plot (documentaries, reunions, anthologies). *Active.*

**D-14 Chunking: sentence-aware, 180-word target, 30-word overlap.** Plot paragraphs are separated by single `\n` in Wikipedia plain text, so newline counts as a sentence boundary; abbreviations (Mr., Dr., U.S.) do not split. Trial on 20 films: 114 chunks (5.7/film), average Plot chunk 152 words, max 180, all Leads single chunks. Full corpus: 27,418 chunks. A short tail chunk (min 32 words) is tolerated. *Active; chunk size untuned.*

**D-15 Text is normalised to `\n`, never `AppendLine`.** `\r\n` on Windows made hashes differ per OS and added junk to embedded text. *Active.*

**D-16 Embedding prefixes are config, applied at embed time and never stored.** `Ai:DocumentPrefix` / `Ai:QueryPrefix` (`AiOptions`); stored `DocumentText` is prefix-free. Required once models changed (nomic: `search_document: ` / `search_query: `; embeddinggemma: `title: none | text: ` / `task: search result | query: `). Missing prefixes silently degrade results. *Active.*

## 3. Retrieval

**D-17 Combined retrieval: `distance = min(film vector, best Lead/Plot chunk)`.** Golden v1 (60 q, w=0.08): FilmOnly MRR 0.682 / recall@50 83.3; ChunksOnly 0.757 / 91.7; Combined 0.764 / 93.3. Golden v2 (120 q, nomic, w=0): 0.499 / 0.675 / 0.694. The film vector adds little over chunks but is cheap. *Active.*

**D-18 Exact scan, fixed pool, then rerank.** At ~5k films / ~27k chunks exact cosine scans take milliseconds. HNSW with default `hnsw.ef_search` = 40 lost recall (Parasite, Whiplash fell out of the pool; recall 83.3 -> 80.0 at w=0). The candidate pool (50 nearest by distance) is chosen *before* popularity is applied, so recall@50 must be constant across weights; a change means contamination (this was observed once, then fixed). *Active; revisit ANN at ~10x scale.*

**D-19 Popularity prior `score = (1 - distance) + w * log10(votes)`.** History: it was the biggest single gain on thin film-level text (nomic, 60 q: MRR 0.504 -> 0.682 at w=0.08; sweep monotonic to 0.12) because people usually mean the famous film and it fixes sequel/original confusion. On the balanced golden v2 with nomic chunks it hurt (Combined MRR 0.694 -> 0.615; test split 0.702 -> 0.433; obscure top-1 69.0 -> 17.2). With embeddinggemma it helps again. Sweep (Combined, 120 q): w=0 0.856; 0.02 0.891; **0.04 0.902**; 0.08 0.902. **w=0.04 chosen**: same MRR as 0.08 but 0.08 drops obscure top-1 from 82.8% to 72.4% and test MRR from 0.893 to 0.865. Famous/mid/obscure MRR at 0.04: 0.919/0.895/0.874. *Active; the best form (additive log, margin-gated tie-break, etc.) is still open.*

**D-20 Deferred, not rejected:** query rewriting (HyDE-style), LLM reranking, hybrid full-text search, bigger candidate pool. Reason: after the model switch only 3/120 queries miss the top 50 (Superman: "alien on a farm" vs "Kal-El in Kansas"; Oldboy and Dogville: scene-level queries). Revisit if Indian-film/Hinglish queries show a vocabulary gap. *Open.*

**D-21 Embedding model = `embeddinggemma` (768-d).** Bake-off (isolated `bk_*` tables, Combined, w=0, 120 q):

| model | top-1 | top-5 | recall@50 | MRR@10 | test MRR | spread top1-top50 | embed/s |
|---|---|---|---|---|---|---|---|
| nomic-embed-text | 60.8 | 82.5 | 93.3 | 0.694 | 0.702 | 0.073 | 61 |
| bge-m3 | 58.3 | 78.3 | 90.8 | 0.671 | 0.733 | 0.095 | 32 |
| qwen3-embedding:0.6b | 66.7 | 83.3 | 98.3 | 0.738 | 0.745 | 0.143 | 34 |
| mxbai-embed-large | 70.8 | 90.0 | 97.5 | 0.789 | 0.785 | 0.127 | 34 |
| **embeddinggemma** | **78.3** | **95.0** | 97.5 | **0.852** | **0.855** | 0.172 | 41 |

The nomic row reproduced the production baseline exactly (harness validated). A wider score spread mostly tracked better ranking (bge-m3 is the exception). Reasons to pick it: best on every headline metric and on the held-out split, same dimension as the schema (no migration), small, fast, and believed multilingual (**verify with Hinglish/Indian-cinema queries**). Large models (qwen3 4B/8B) were excluded on purpose: this is a learning/portfolio project, not a maximum-quality product, and pgvector indexes cap at about 2,000 dimensions. Caveat: prefixes for non-winning models were taken from third-party docs and may handicap them. *Active; pin the digest from `ollama show embeddinggemma`.*

## 4. Evaluation

**D-22 Golden set v2: 120 queries, hand-labelled.** Fields: `type` (plot/vibe/detail/meta), optional `split` (`test` = blind), fame bucket derived from vote rank (top 500 / 501-2000 / rest). Built after the first 60 (almost all famous films) showed the headline MRR was carried by famous films (famous 0.882 vs mid 0.219 on 8 queries). A draft batch of ~60 new queries was rejected because many descriptions did not match the films (wrong protagonist, setting or plot); label noise makes a correct system look broken. The accepted set was rewritten and checked, and labels absent from the database were removed. *Active; `meta`/`detail` still only 6/7 queries.*

**D-23 Eval rules.** Label guard (aborts on labels not in the DB); never edit the golden set to fit the system; new queries are written from memory without reading the film's TMDB/Wikipedia text; log every experiment in `RESULTS.md`; report counts next to percentages (N is small; <3-5 points is noise); compare only within the same golden version, pool mode (exact vs approximate) and model/prefix. *Active.*

**D-24 Diagnose misses by true rank, not by eyeballing.** On nomic, all 8 misses had correct articles and 5-7 chunks (no data bug) but ranked 64-1283 of 5,039 with similarity gaps of only 0.04-0.09 to the winner (nomic's scores sit in a 0.56-0.75 band). That localised the problem to model quality and motivated the bake-off. *Done.*

## 5. Process and scope

**D-25 Working style.** One concept at a time; for genuinely new ideas (embeddings, retrieval, evaluation) the owner writes the core code and the assistant reviews, for boilerplate the assistant writes directly; verify current facts (versions, terms, rate limits, model tags) before instructing; concise answers.

**D-26 Corpus expansion is gated, not bulk.** Rejected: +2,500 arbitrary films (only more obscurity). Planned: a curated set of fewer than ~600 new films relevant to the test users: Indian-language films (Hindi/Tamil/Telugu/Malayalam/Kannada top 250-500 via TMDB `discover` with `with_original_language`), IMDb Top 100, AFI 100, BFI 250, Letterboxd 500 (check terms first; likely redundant). Resolution: TMDB discover returns ids directly; list titles resolve through TMDB `/find` (IMDb ids) or `/search/movie`. Many overlap the existing corpus. Add ~15 golden queries for Indian films, including Hinglish/Roman Urdu. *Planned.*

**D-27 Licensing posture.** TMDB attribution notice and logo on a credits page; refresh within the allowed window; no training use. Wikipedia text is CC BY-SA 4.0: source link wherever an excerpt is shown; article text not committed (`eval/wiki-samples/` gitignored). IMDb datasets only for personal, non-commercial list building; no scraping. No scraped reviews. *Active; credits page pending.*

**D-28 Explicitly rejected:** fine-tuning an embedding model (60-120 queries is far too little and it would contaminate the eval); large embedding models; Azure now; GitHub Models as a free LLM host (reported retired July 2026; verify before relying on any free hosted-model tier).

## 6. Experiment log (compact)

Golden v1 = 60 queries (exact pool unless noted), nomic-embed-text, K=50.

| id | experiment | top-1 | top-5 | recall@50 | MRR@10 |
|---|---|---|---|---|---|
| 00 | film text, title first | 31.7 | 60.0 | 76.7 | 0.435 |
| 01a | title last | 38.3 | 65.0 | 76.7 | 0.483 |
| 01b | no title/year | 40.0 | 61.7 | 83.3 | 0.504 |
| 02 | + popularity w=0.04 / 0.08 / 0.12 | 53.3 / 60.0 / 63.3 | 76.7 / 76.7 / 78.3 | 83.3 | 0.630 / 0.682 / 0.697 |
| 05 | Combined (w=0.08) | 68.3 | 86.7 | 93.3 | 0.764 |

Golden v2 = 120 queries.

| id | experiment | top-1 | top-5 | recall@50 | MRR@10 |
|---|---|---|---|---|---|
| 06a | nomic FilmOnly w=0 / 0.08 | 40.0 / 45.8 | 62.5 / 65.0 | 85.0 | 0.499 / 0.544 |
| 06c | nomic ChunksOnly w=0 / 0.08 | 59.2 / 51.7 | 80.8 / 71.7 | 92.5 | 0.675 / 0.602 |
| 06d | nomic Combined w=0 / 0.08 | 60.8 / 51.7 | 82.5 / 75.0 | 93.3 | 0.694 / 0.615 |
| 08 | embedding bake-off | see D-21 | | | |
| 09 | gemma Combined w=0 | 79.2 | 95.0 | 97.5 | 0.856 |
| 09 | gemma Combined w=0.02 | 84.2 | 95.0 | 97.5 | 0.891 |
| 09 | **gemma Combined w=0.04 (chosen)** | **85.8** | **95.8** | 97.5 | **0.902** (tune 0.906, test 0.893) |
| 09 | gemma Combined w=0.08 | 86.7 | 95.8 | 97.5 | 0.902 (test 0.865) |

## 7. Incidents and lessons

- EF Core 11 leaked in through unpinned packages (D-02).
- Builder change did not re-embed because freshness was checked before building (D-07).
- `AppendLine` produced `\r\n`; hashes differed by OS (D-15).
- Anonymous/fake-contact Wikimedia traffic was throttled instantly (D-12).
- Pool contamination: popularity influenced which films entered the pool, making recall vary with weight (D-18). Separately, comparisons across exact and HNSW runs were mistaken for experimental effects.
- LLM-style invented descriptions in the golden set did not match films (D-22).
- Tuning one parameter (w) on a famous-heavy set produced a value that failed on the blind split (D-19): always check `test` and the fame buckets before adopting a tuned value.
- Many TMDB titles differ from common spellings (WALL-E with a middle dot, Philosopher's Stone), so labels must be copied from the database.
- 2 rows stayed on the old embedding model because the rebuild pass only covered the discover window, and search had no model filter (D-29).
- The first run of the fallback-aware builder re-embedded 38 stored films in the rebuild pass. Cause not identified: the builder is byte-identical for non-empty overviews, so stale hashes from earlier runs are most likely. RESULTS 10a is the check.
- 2 rows stayed on the old embedding model because the rebuild pass covered only the discover window and search had no model filter (D-29).
- The first fallback-aware ingest re-embedded 38 stored films in the rebuild pass. Cause not identified; most likely stale hashes from earlier runs (the builder is byte-identical for non-empty overviews). RESULTS 10a is the check.

## 8. Open decisions

1. Where the query embedder runs in production (free hosts have no GPU; embeddinggemma is small, so CPU-hosted Ollama may be viable; **unverified**), or whether the API runs on the owner's machine behind a tunnel for test users.
2. Hosted Postgres with pgvector and its size cap (unverified); likely need to exclude `FilmArticles` and possibly the film `DocumentText` from the deployed DB.
3. Poster images (needs `poster_path` stored; TMDB image terms) and excerpt display (needs best-matching chunk text and source article in the API response).
4. "I don't know" threshold: needs a raw cosine in `SearchHit` and calibration (gemma scores are lower and more spread than nomic's).
5. Final form of the popularity prior (additive log vs gated tie-break) once the corpus grows.
6. Whether to keep the Wikidata-awards phrase idea (D-09).
7. Letterboxd data source and terms (D-26).
8. Rows that left the top-5,000 window are never refreshed from TMDB: include all stored ids in the fetch loop, or remove them (D-29).

## 9. Entries added later

**D-29 Rebuild pass covers every stored film; search scans only the configured model.** After the switch to embeddinggemma, 2 of 5,063 rows were still on `nomic-embed-text`. The rebuild pass loaded only films inside the discover set, so rows outside it were never re-embedded (probable cause; the two films' vote counts were not checked). A nomic vector against a gemma query vector gives a meaningless distance, and `FilmSearchService` had no model filter. Fix: the rebuild pass iterates all of `db.Films`; film and chunk predicates require `EmbeddingModel == Ai:EmbeddingModel`. All rows are now on gemma. *Open:* rows outside the window are never refreshed from TMDB (D-27); not a priority. *Active.*

**D-30 Curated corpus mechanism.** `Ingest:ExtraIdsFile` (JSON `[{tmdbId, source}]`) is unioned into the discover set, so every existing step runs unchanged. `Films.Collections text[]` records source lists, including for films already in the base corpus. Curated films with an empty English overview are kept. `DocumentBuilder.Build(film, overviewFallback)` uses the Wikipedia Lead (`Lead`, chunk 0) as the overview and returns `""` when there is no text; such a film gets no vector until `wiki-plots` has run and a second ingest rebuilds it. The Lead is used at build time only and never copied into `Overview`. Output is byte-identical for non-empty overviews. In this run no film had an empty overview, so the fallback was never exercised. *Active.*

**D-31 Extras composition (refines D-26).** `extras-build` writes `data/extra-ids.json` from TMDB `discover/movie` sorted by vote count with `with_original_language`: hi 500, ta/te/ml/kn 50 each (`Extras:Counts`), plus the CSV lists in `data/lists/` (D-33). Hindi is weighted most because the test users skew that way. 693 of the first 700 ids were new films, not the heavy overlap with the base 5,000 that was expected. *Active.*

**D-32 Golden v3 = 145 queries.** v2 (120) + 15 Indian-cinema queries (`tune`) + 10 Indian-cinema queries (`test`; blind when written, seen since, so not for tuning). Test split 45, tune 100. The 135-query rows in RESULTS are a draft. Numbers on v3 are not comparable with v2. *Active.*

**D-33 Curated lists: AFI 100 (2007) and BFI Sight & Sound 2022 critics' list; IMDb Top 100 dropped.** Both are fixed editions checkable against a source (Wikipedia table; bfi.org.uk). The BFI list has 263 films because of ties; *Twin Peaks: The Return* (TV) is excluded and *Histoire(s) du Cinéma* dropped (split into parts on TMDB). CSV format `title,year[,imdbId[,tmdbId]]`: the resolver matches by year within 1 and exact normalised title; failures go to `data/extras-unresolved.txt` and are fixed with an explicit id (a `tmdbId` bypasses lookup). Tags `afi100`, `bfi250`. The IMDb Top 100 changes over time and IMDb data is personal/non-commercial only. *Active.*

**D-34 Popularity weight stays at w=0.04 on the enlarged corpus.** Re-swept 0.00 to 0.04 on golden v3 (RESULTS 3.1): best overall top-1 without a material hit to mid and obscure queries. Accepted trade-off: the Indian-cinema block ranks slightly lower at 0.04 than at 0 (derived from subtraction, not measured per language). The sweep did not test above 0.04. *Active; per-language numbers still to come.*

**D-35 Pure logic extracted from services for testing.** `Reranker` (distance per mode, score `(1 - d) + w*log10(max(votes,1))`, rerank of a given pool), `IngestRules` (`CanSkipFetch`, `NeedsEmbedding`, used by both the rebuild pass and the fetch loop) and `GoldenSet` (loader/validator shared by Eval and tests). Why: the pool-fixing and re-embed rules are the invariants that broke before (D-07, D-18) and were previously only checkable by running eval. Evidence of neutrality: eval 12a equals 11a on golden v3. The pool is still chosen in SQL by distance only; `Reranker` only reorders it. `SearchOptions.PopularityWeight` code default aligned to 0.04 (D-19); `IFilmSearchService` lost its throwing default body. *Active.*

**D-36 Integration tests use a real pgvector container and fixed-angle vectors.** Testcontainers (`pgvector/pgvector:pg17`, image passed to the `PostgreSqlBuilder` constructor; the parameterless constructor is obsolete) with the real EF migrations (`MigrateAsync`), a fake embedder returning one fixed query vector, and films/chunks at chosen angles so cosine distance is exact. Covers exact-scan order, pool fixing at weights 0/0.04/10, rerank, model filter, section filter, rows with no film vector. `[DockerFact]`/`[DockerTheory]` skip when `docker version` fails (xUnit 2.9.3 has no dynamic skip), so the laptop stays green; CI runners have Docker. Cost: first desktop run pulls the image. *Active.*

**D-37 API tested through `WebApplicationFactory` with a fake `IFilmSearchService`.** Documents current contract: `q` required (400), trimmed, `limit` clamped 1-20 (default 5), non-numeric `limit` 400, camelCase JSON `tmdbId/title/year/score`. `Program` made `partial` for the factory. Packages pinned to 10.x (`Microsoft.AspNetCore.Mvc.Testing`, `Testcontainers.PostgreSql` 4.17.0, released 2026-11-16). *Active.*

**D-38 API hardening and response contract (8.3a).** /health (liveness only); IExceptionHandler -> ProblemDetails, 503 for Ollama/Postgres/timeouts and 500 otherwise, no exception text in the body; CORS allow-list from `Cors:AllowedOrigins` (default none); fixed-window rate limit 30/min per remote IP on /api/search (configurable; 429 + Retry-After); q required and max 500 chars; logs carry result count and latency only, and the framework request log (which includes the query string) is held at Warning. `SearchHit` gained trailing optional members (raw `Similarity`, genres, directors, overview, `WikipediaTitle`, best Lead/Plot chunk as `MatchedSection`/`MatchedExcerpt`), filled only when `SearchOptions.IncludeDetails` is true; the API forces it on, Eval leaves it off, so ranking and eval are unchanged. PosterPath deferred to the front-end step. *Active.*

**D-39 Container and compose profile (8.3b).** Multi-stage Dockerfile (sdk:10.0 -> aspnet:10.0, non-root, port 8080, config via environment variables). Compose `app` profile runs the API next to Postgres; Ollama stays on the host (`host.docker.internal`, D-03). HTTPS redirection disabled in the container (`HttpsRedirection=false`). No migrations in the image (bundle in 8.5), no container healthcheck (no curl). Rate limiting by remote IP needs forwarded-headers handling before deployment (8.6). *Active.*

**D-40 Front-end: one static page, no build step (8.4a).** `wwwroot/index.html` served by the API (`UseDefaultFiles`/`UseStaticFiles`), vanilla JS, inline SVG icons (no emojis), CSS-variable themes (dark and light, Letterboxd/TMDB-like palette, toggle persisted in localStorage). Query lives in the URL hash so it never reaches server logs. Matched Plot excerpts are collapsed and badged as possible spoilers. Extension points for v2: `VIEWS` (routes/nav), `CARD_ACTIONS` (per-card buttons), `api` (endpoints); `SHOW_PLANNED` previews disabled nav items. Credits view carries the TMDB notice and logo, Wikipedia CC BY-SA and Wikidata attribution; a test asserts the attribution strings. CSP deferred to 8.6. *Active.*

**D-41 Posters (8.4b).** `Films.PosterPath` stores only the TMDB path; images are hotlinked from `image.tmdb.org/t/p/{w185|w342}`, never stored or proxied. `null` = not fetched, `""` = TMDB has none (API returns null for both). Existing rows get paths from `--Mode=posters` (the 30-day fresh-skip means normal ingest would never revisit them); new and refreshed films get it in `ApplyMovieDetails`. Cost: about one TMDB request per film. *Active.*

**D-42 CI/CD (8.5).** One workflow, two jobs. `test`: `dotnet test` on `ubuntu-latest`; integration tests use Testcontainers (the fixture has no connection-string path), so no `services:` Postgres. `DockerFact` skips silently without Docker, so CI greps the test output and fails on any skipped test. `docker`: image build with `load`, smoke test of `/health` (liveness only, needs no DB or Ollama), then push to GHCR (free, no signup) on `main` only, tagged `sha-<short>` and `latest`. GPU eval stays out of CI. Actions pinned by major version after checking current docs (older v4/v5 plans ran on Node 20, removed Sept 2026). No NuGet cache (no lock files). *Deferred to 8.6:* EF migration bundle and the real deploy step (target undecided, D section 8 item 1). *Active.*

**D-43 Deployment (8.6).** Azure Container Apps (Consumption, Southeast Asia): one app, two containers on localhost, 1.0 vCPU / 2 GiB total, scale-to-zero. `api` is the CI image (public GHCR package, no secrets, no Wikipedia text). `ollama` is a CPU-only image with `embeddinggemma` (digest 85462619ee72, Ollama 0.40.12) baked in, kept in private ACR because Gemma's terms attach conditions to redistribution. DB: Neon Free (Postgres 17, Singapore); the data was restored with `pg_dump -Fc` excluding `bk_*` and `FilmArticles` data. The connection string is a Container App secret; ACR pull uses a managed identity. *Why:* free hosts have no GPU, so queries must be embedded on CPU. Measured on 2 CPUs: warm 0.08-0.13 s, cold load 1.6-2.4 s, 659 MiB loaded. Eval with CPU embeddings equals GPU on golden v3 (13a-c), so no re-embed. The slim image drops the GPU backends (3.88 GB to 646 MB compressed), which is what makes scale-to-zero viable. Neon exact scan over 32k chunks: 219-236 ms warm, 451 ms first. Observed end-to-end warm responses are under 1 s (no measured cold start yet). *Rejected:* Hugging Face Docker Spaces (paid plan), free Azure VMs (1 GiB), an all-in-one VM on the $200 credit (30 days), hosted embedding APIs and Qwen embedding (model change, re-embed and re-eval; Qwen scored lower in the bake-off), `qwen3:8b` (v2 only). *Costs and limits:* relies on the always-free Container Apps grant (about 50 active hours/month at this size); the $200 credit expires after 30 days, after which the subscription is disabled unless upgraded to pay-as-you-go (free amounts continue); one free account per customer. *Not done:* CD from CI (manual `az containerapp update`), cold-start measurement, rate-limit-by-real-IP verification. *Active.*

**D-44 Continuous deployment (completes 8.5/8.6).** A `deploy` job in `ci.yml`, main only, after `test` and `docker`, in the GitHub environment `production`. Auth is OIDC (`azure/login@v3`, Node 24) as a dedicated user-assigned managed identity, `cinefind-deployer`, with Contributor on `cinefind-rg` (the group holds only this project) and a federated credential for `environment:production`. No Azure credentials are stored; only three identifiers are GitHub secrets (client, tenant and subscription ids). The job updates only the `api` container image to `sha-<7>`, the tag the docker job just pushed, so secrets, env vars, scale settings and the Ollama sidecar are untouched. The Ollama image, data refreshes and schema migrations stay manual. Smoke test: a fixed-phrase `/api/search` must return 200 (covers API, Ollama sidecar and Neon; up to 12 tries 10 s apart for scale-from-zero); only the status code is printed. *Lesson:* the credential subject must be the ID form GitHub now sends (`repo:<owner>@<ownerId>/<repo>@<repoId>:environment:production`); the classic form gave AADSTS700213. Rollback: `az containerapp update ... --image <previous sha tag>`. Supersedes the "CD not done" note in D-43. *Active.*

**D-45 TasteMatch v2 (9a): film-vector centroid, franchise exclusion before the pool.** `GET /api/taste?ids=…` takes 1-4 TMDB ids; the taste vector is the mean of the L2-normalised film vectors, re-normalised (null if the seeds cancel out, 422). Film vectors only: they carry genre, director, themes and reception, chunks are plot fragments. Exact scan over films on the configured model; seeds and their TMDB collection are removed in SQL before the 50-film pool is cut (otherwise sequels eat the pool), then `Reranker` (FilmOnly) reorders the pool; popularity never decides pool membership. `Taste:PopularityWeight` defaults to 0.02, untuned (9b). `Films.FranchiseId` (TMDB collection id; null = not fetched, 0 = none) and `FranchiseName`, backfilled with `--Mode=franchise` because the 30-day fresh-skip never refetches existing rows: 1,809 of 5,924 films are in a collection. Coverage limits: remakes and reboots are not in a collection, and Indian franchises are patchy. Each hit carries the nearest seed and shared genres, directors and keywords (no LLM). `GET /api/films/lookup?title=` feeds the seed picker (own rate-limit policy). Retrieval stays on embeddinggemma; qwen3:8b is only for optional explanations (desktop). *Open:* mean against max-similarity and the weight sweep (9b). *Active.*

**D-46 TasteMatch defaults (9b): Centroid, w=0.04; the taste eval is a sanity check, not a tuning target.** Taste has no objective answer: the 25 seed sets (`eval/taste-golden.json`, 17 tune / 8 test, written from memory) hold subjective "alike" judgements, so the model is not tuned toward them. Evidence (RESULTS 14a): the popularity baseline reaches 12.0% hit@10 against 88-100% for Centroid and MaxSim; with franchise exclusion off 18.6% of the top 10 (25.7% on franchise seeds) comes from the seed's own collection, with it on 0.0%; Centroid and MaxSim are within noise (w=0.04: MRR@10 0.661 against 0.617, recall@20 49.9% against 54.9%); the weight sweep rises monotonically to 0.04 (Centroid MRR 0.499 / 0.603 / 0.661) and hit@10 saturates at 100%. Decision: Centroid by default (simpler), MaxSim kept as `Taste:Aggregation`; `Taste:PopularityWeight` 0.04, as in search (D-19), mainly to keep very obscure films out of recommendations. Weights above 0.04 were not tested, and no further tuning to subjective labels is planned. Supersedes the 0.02 default in D-45. Caveats: N=25, famous-heavy acceptable lists, recall@20 is only meaningful relative to other runs. *Active.*

**D-47 Taste front-end (9c).** A `/taste` view in the existing static page: a token input of 1-4 picks with debounced typeahead on `/api/films/lookup`, live recommendations from `/api/taste` (350 ms debounce after the last change), cards with a "Because you picked X · shares …" line. Picks live in `sessionStorage` and in the hash (`#/taste?ids=…`, updated with `replaceState` so Back is not flooded), so links are shareable; `GET /api/films?ids=` restores a link's picks (max `Taste:MaxSeeds`). An "Add to taste" card action (`CARD_ACTIONS`) on search and taste cards feeds the same picks, with a nav badge for the count. No new dependency, no build step. *Active.*

**D-48 Taste deployment (9e).** Order: migrate Neon, copy data, then push (CD deploys the code that needs the columns). Schema via `dotnet ef migrations script --idempotent` applied with psql, which avoids the untested `--connection` path and keeps the connection string in the shell. `FranchiseId`/`FranchiseName` copied from the local DB with a `\copy` temp-table `UPDATE` (5,924 rows, 0 unfetched, 4,115 none, 1,809 in a collection, matching local) instead of re-running `--Mode=franchise` against Neon or a full dump/restore. The new columns are nullable and additive, so rolling the code back does not need a DB rollback. The CD smoke test covers only `/api/search`; `/api/taste`, `/api/films` and `/api/films/lookup` were checked by hand after the deploy. *Active.*
