# CineFind retrieval results

Experiment log. Raw outputs: `eval/results/<id>-<name>.txt`. Reasons for each decision: `docs/DECISIONS.md`. Append new rows; do not rewrite old ones.

## How to read this file
- **Golden v1:** 60 queries, mostly famous films. **Golden v2:** 120 queries (`tune` 85 / `test` 35) with type and fame tags. Compare numbers only within the same golden version, pool mode (exact scan), model and prefix.
- top-k = share of queries whose film is in the top k. recall@50 = found anywhere in the 50-film pool. MRR@10 = mean of 1/rank within the top 10 (0 if absent).
- N is small: one query = 1.7 points on v1 and 0.8 on v2. Differences under about 3-5 points are noise.
- `–` = not recorded.

## 1. Golden v1 (60 queries), nomic-embed-text, exact pool, K=50

### 1.1 Embedded text (film-level vectors, w=0)
| id | experiment | top-1 | top-5 | top-10 | recall@50 | MRR@10 | verdict |
|---|---|---|---|---|---|---|---|
| 00 | title/year first in embedded text | 31.7 | 60.0 | 66.7 | 76.7 | 0.435 | worst on every metric |
| 01a | title/year last | 38.3 | 65.0 | 68.3 | 76.7 | 0.483 | best top-5 of the three, lowest recall |
| 01b | **no title/year** | 40.0 | 61.7 | 68.3 | 83.3 | 0.504 | **kept** (D-08): best recall and MRR |

### 1.2 Popularity rerank on 01b (02)
`score = cosine_similarity + w * log10(vote_count)` over the top 50 by cosine.

| w | top-1 | top-5 | top-10 | recall@50 | MRR@10 |
|---|---|---|---|---|---|
| 0.00 | 40.0 | 61.7 | 68.3 | 83.3 | 0.504 |
| 0.01 | 43.3 | 68.3 | 73.3 | 83.3 | 0.543 |
| 0.02 | 51.7 | 71.7 | 78.3 | 83.3 | 0.605 |
| 0.04 | 53.3 | 76.7 | 78.3 | 83.3 | 0.630 |
| 0.06 | 56.7 | 76.7 | 80.0 | 83.3 | 0.662 |
| 0.08 | 60.0 | 76.7 | 80.0 | 83.3 | 0.682 |
| 0.12 | 63.3 | 78.3 | 80.0 | 83.3 | 0.697 |

Default `w = 0.08` at the time (superseded by D-19: 0.04 with embeddinggemma). recall@50 is constant across `w`, as it must be when the pool is fixed.

### 1.3 Wikipedia Lead/Plot chunks, w=0.08 (05)
| id | mode | top-1 | top-5 | top-10 | recall@50 | MRR@10 | verdict |
|---|---|---|---|---|---|---|---|
| 05a | FilmOnly | 60.0 | 76.7 | 80.0 | 83.3 | 0.682 | same as 1.2 at w=0.08 |
| 05b | ChunksOnly | 68.3 | 85.0 | 86.7 | 91.7 | 0.757 | |
| 05c | **Combined** (min distance) | 68.3 | 86.7 | 86.7 | 93.3 | 0.764 | **kept** (D-17) |

## 2. Golden v2 (120 queries)

### 2.1 nomic-embed-text, mode x weight (06)
| id | mode | w | top-1 | top-5 | top-10 | recall@50 | MRR@10 | notes |
|---|---|---|---|---|---|---|---|---|
| 06a | FilmOnly | 0.00 | 40.0 | 62.5 | 68.3 | 85.0 | 0.499 | |
| 06b | FilmOnly | 0.08 | 45.8 | 65.0 | 71.7 | 85.0 | 0.544 | |
| 06c | ChunksOnly | 0.00 | 59.2 | 80.8 | 82.5 | 92.5 | 0.675 | |
| 06c2 | ChunksOnly | 0.08 | 51.7 | 71.7 | – | 92.5 | 0.602 | from the D-17 log |
| 06d | **Combined** | 0.00 | 60.8 | 82.5 | 84.2 | 93.3 | 0.694 | best on nomic; test 0.702 |
| 06e | Combined | 0.08 | 51.7 | 75.0 | 80.8 | 93.3 | 0.615 | prior hurts obscure films; test 0.433, obscure top-1 69.0 to 17.2 |

### 2.2 Embedding bake-off (08), Combined, w=0, isolated `bk_*` tables
| model | dims | top-1 | top-5 | recall@50 | MRR@10 | test MRR | score spread top1-top50 | embed/s |
|---|---|---|---|---|---|---|---|---|
| nomic-embed-text | 768 | 60.8 | 82.5 | 93.3 | 0.694 | 0.702 | 0.073 | 61 |
| bge-m3 | 1024 | 58.3 | 78.3 | 90.8 | 0.671 | 0.733 | 0.095 | 32 |
| qwen3-embedding:0.6b | 1024 | 66.7 | 83.3 | 98.3 | 0.738 | 0.745 | 0.143 | 34 |
| mxbai-embed-large | 1024 | 70.8 | 90.0 | 97.5 | 0.789 | 0.785 | 0.127 | 34 |
| **embeddinggemma** | 768 | **78.3** | **95.0** | 97.5 | **0.852** | **0.855** | 0.172 | 41 |

The nomic row reproduces 06d exactly (harness check). Per-model prefixes for the non-winners came from third-party docs. The gemma row here and 09 at w=0 differ by one query (78.3/0.852 vs 79.2/0.856); different tables, not investigated.

### 2.3 embeddinggemma, Combined (09)
| w | top-1 | top-5 | top-10 | recall@50 | MRR@10 | notes |
|---|---|---|---|---|---|---|
| 0.00 | 79.2 | 95.0 | – | 97.5 | 0.856 | |
| 0.02 | 84.2 | 95.0 | – | 97.5 | 0.891 | |
| **0.04** | **85.8** (103/120) | **95.8** | 95.8 | 97.5 (117/120) | **0.902** | **chosen** (D-19). tune 0.906, test 0.893. Famous/mid/obscure MRR 0.919/0.895/0.874. Obscure top-1 82.8% |
| 0.08 | 86.7 | 95.8 | – | 97.5 | 0.902 | test 0.865, obscure top-1 72.4% |

Model digest: **not recorded.** Run `docker exec ollama ollama show embeddinggemma` and paste it here.

## 3. Corpus increment (golden v3 unless stated)
Model: embeddinggemma, Combined, w=0.04. Ids: `data/extra-ids.json` (hi 500, ta/te/ml/kn 50 each = 700 + AFI100 and BFI250). Rules: label guard passes; recall@50 compared with 10a; tune and test compared separately.

| id | change | films | top-1 | top-5 | top-10 | recall@50 | MRR@10 | tune | test | verdict |
|---|---|---|---|---|---|---|---|---|---|---|
| 10a | baseline: all rows on gemma, model-guarded search (golden v2) | – | pending | | | | | | | |
| 10b | + 700 curated ids, golden v2 (120) | – | pending | | | | | | | test split matches baseline (see 10c) |
| 10c0 | golden v3 draft (135), w=0.00 | 5,756 | … | superseded by 10d0 |
| 10c | golden v3 draft (135), w=0.04 | 5,756 | … | superseded by 10d; 15 new queries in `tune` |
| 10d0 | golden v3 (145), w=0.00 | – | 71.0 (103/145) | 87.6 | 89.7 | 95.2 (138/145) | 0.781 | 0.783 | 0.776 | |
| 10d | **golden v3 (145), w=0.04** | – | **76.6 (111/145)** | 89.0 | 89.7 | 95.2 (138/145) | **0.818** | 0.836 | 0.777 | test split grew 35 to 45; not comparable with earlier test numbers |
| 11a | golden v3 (145), w=0.04, + AFI 100 and BFI 250 | 5,756 | 76.6 | 89.0 | 89.7 | 95.2 | 0.818 | 0.836 | 0.777 | w=0.04 kept (D-34) |
| 12a | 8.2 refactor (Reranker extracted, GoldenSet shared), golden v3 (145), w=0.04 | 5,756 | 76.6 | 89.0 | 89.7 | 95.2 | 0.818 | 0.836 | 0.777 | identical to 11a: refactor is behavior-neutral |



### 3.1 Weight re-sweep on the enlarged corpus (golden v3, 145; Combined, gemma)
w	top-1	top-5	recall@50	MRR@10	tune	test	obscure top-1
0.00	71.0	87.6	95.2	0.778	72.0	68.9	64.2
0.02	75.2	87.6	95.2	0.810	79.0	66.7	60.4
0.03	74.5	87.6	95.2	0.806	79.0	64.4	58.5
**0.04**	**76.6**	**89.0**	95.2	**0.818**	**80.0**	68.9	60.4

## Model

Model: `embeddinggemma`, digest `85462619ee72` (gemma3 architecture, 307.58M parameters, 768-d, context 2048, BF16, Gemma Terms of Use, last modified 2025-03-24). Recorded 2026-12-09.


## Findings
- Removing the title from the embedded text helped (nomic, v1). With the title first, word overlap dominated ("hitman" returned *Hit Man*).
- Wikipedia chunks fixed most first-stage misses: recall@50 83.3 to 93.3 (v1, Combined vs FilmOnly). TMDB overviews omit what people remember (Die Hard's never mentions New York or Christmas Eve).
- Model choice mattered more than any tuning: embeddinggemma over nomic is +0.16 MRR at w=0.
- The popularity prior was the largest gain on thin film-level text (v1), hurt on the balanced v2 set with nomic, and helps again with gemma. `w=0.04` beat 0.08 on obscure and test numbers.
- Reranking cannot change recall@50. Any change across a sweep means the pool is not fixed.
- Scores are not cosines after the boost. A raw `Similarity` is needed before any "I don't know" threshold.
- Golden v3 (145) adds 10 blind Indian-cinema `test` queries (4 plot/Hinglish, 2 meta, 2 detail, 2 vibe). 8/10 enter the top 50; misses: *Dhoom (2004)* (generic query), *Gangs of Wasseypur - Part 1 (2012)*.
- By subtraction (assumes the old 35 test queries are unchanged), the new block scores about 4/10 top-1 and MRR 0.50 at w=0, and about 2/10 and 0.37 at w=0.04, while the old 35 test queries gain from w. Obscure top-1 60.4 vs 64.2 (2 queries). Noise-level, same direction as D-19; to be tested in the re-sweep.
- Famous/mid/obscure MRR at w=0.04: 0.919/0.873/0.669.
- Corpus increment (`extras-build`, 700 ids): films 5,063 to 5,756 (+693; 7 of the 700 were already present). Chunks 27,418 to 31,273 (+3,855, about 5.6 per new film). 0 films have an empty overview, so the Wikipedia-Lead fallback never ran: all 700 had English overviews. 16 films have no English Wikipedia title. All rows on embeddinggemma, 0 without a vector.
- Curated lists: AFI 100 (2007) resolved 98/100 and BFI S&S 2022 critics' list 246/263 on the first pass. The 19 failures were fixed with explicit ids (14 TMDB ids, 4 IMDb-id rows covering 3 films); *Histoire(s) du Cinéma* was dropped because TMDB splits it into parts. Final lists: 100 + 262 rows. Unresolved after the fix: ‹n›.
- 0 films have an empty English overview, so the Wikipedia-Lead fallback never ran; untested end to end.
- Corpus: ‹films› films, ‹chunks› chunks, all on embeddinggemma, 0 without a vector.

## 4. Deployment checks (golden v3, Combined, gemma, w=0.04)
Embedder only; DB unchanged. Ollama 0.40.12, `embeddinggemma` digest `85462619ee72`.

| id | embedder | top-1 | top-5 | top-10 | recall@50 | MRR@10 | verdict |
|---|---|---|---|---|---|---|---|
| 13a | GPU (desktop container) | 76.6 (111/145) | 89.0 | 89.7 | 95.2 | 0.818 | = 12a |
| 13b | CPU, 2 CPUs, full image | 76.6 (111/145) | 89.0 | 89.7 | 95.2 | 0.818 | identical to GPU |
| 13c | CPU, slim image (deployed) | 76.6 (111/145) | 89.0 | 89.7 | 95.2 | 0.818 | identical; tune/test splits not recorded |

| measurement | value |
|---|---|
| CPU embed, 2 CPUs: cold / warm | 1.6-2.4 s / 0.08-0.13 s |
| Ollama memory with model loaded | 659 MiB |
| Image: full / slim (compressed) | 3.88 GB / 646 MB |
| Neon Free exact scan (32k chunks), server time | 451 ms first, 219-236 ms warm |
| DB at deploy | 5,924 films, 32,036 chunks, 5,924 embedded |

## Known weaknesses (current)
- 3 of 120 queries miss the top 50: *Superman (1978)* (vocabulary gap), *Oldboy* and *Dogville* (scene-level).
- `detail` and `meta` queries number only 7 and 6. Fame buckets are coarse.
- Indian cinema ranks lower than English-language films: 5 of 25 Indian-cinema queries miss the top 50 or rank below the top 10 (see 10d). Cause not separated between language, popularity weight and query specificity.
- The Lead fallback for films with no English overview is untested end to end.

## 14a. Taste eval (phase 9b): 25 seed sets (17 tune / 8 test), embeddinggemma, pool 50

`Eval__Task=taste dotnet run --project CineFind.Eval -- eval/taste-golden.json` → `eval/results/14a-taste.txt`. The "acceptable" lists are subjective (D-46): read as a sanity check. 1 set = 4 points; treat gaps under about 12 points as noise.

| run | hit@10 | MRR@10 | recall@20 | franchise in top-10 |
|---|---|---|---|---|
| popularity baseline (seeds excluded) | 12.0% | 0.084 | 4.6% | n/a |
| Centroid w=0 | 88.0% | 0.499 | 43.6% | 0.0% |
| Centroid w=0.02 | 96.0% | 0.603 | 46.8% | 0.0% |
| **Centroid w=0.04 (chosen)** | **100%** | **0.661** | **49.9%** | 0.0% |
| MaxSim w=0 | 84.0% | 0.441 | 47.4% | 0.0% |
| MaxSim w=0.02 | 92.0% | 0.551 | 50.8% | 0.0% |
| MaxSim w=0.04 | 100% | 0.617 | 54.9% | 0.0% |
| Centroid w=0.02, franchise exclusion OFF | 88.0% | 0.516 | 46.0% | 18.6% |
| MaxSim w=0.02, franchise exclusion OFF | 80.0% | 0.469 | 50.0% | 19.3% |

hit@50 is 100% in every run and constant across weights (pool fixed). Test split at Centroid w=0.04: hit@10 100% (8/8), MRR 0.542. Franchise-type sets with exclusion off: 25.7% of the top 10 in the seed's own collection.
