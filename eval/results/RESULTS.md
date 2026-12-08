# CineFind retrieval results

Setup: 5,000 TMDB films (top by vote count), `nomic-embed-text` (768-d), pgvector cosine search, 60 golden queries (plot-level descriptions), top-50 candidate pool. Metrics: top-k = share of queries whose film is in the top k; recall@50 = share found anywhere in the pool; MRR@10 = mean of 1/rank within the top 10 (0 if absent). N=60, so one query = 1.7 points; differences under about 3 points are noise.

## Experiment log

| # | experiment | top-1 | top-5 | top-10 | recall@50 | MRR@10 | verdict |
|---|---|---|---|---|---|---|---|
| 00 | baseline: title/year first in embedded text | 31.7 | 60.0 | 66.7 | 76.7 | 0.435 | worst on every metric |
| 01a | title/year last | 38.3 | 65.0 | 68.3 | 76.7 | 0.483 | best top-5 of the three, lowest recall |
| 01b | **no title/year in embedded text** | 40.0 | 61.7 | 68.3 | 83.3 | 0.504 | **kept**: best recall and MRR. Title/year stay in columns for display, filters and lexical search |

### 02: popularity rerank on top of 01b
Top 50 by cosine, then `score = cosine_similarity + w * log10(vote_count)`.

| w | top-1 | top-5 | top-10 | recall@50 | MRR@10 |
|---|---|---|---|---|---|
| 0.00 | 40.0 | 61.7 | 68.3 | 83.3 | 0.504 |
| 0.01 | 43.3 | 68.3 | 73.3 | 83.3 | 0.543 |
| 0.02 | 51.7 | 71.7 | 78.3 | 83.3 | 0.605 |
| 0.04 | 53.3 | 76.7 | 78.3 | 83.3 | 0.630 |
| 0.06 | 56.7 | 76.7 | 80.0 | 83.3 | 0.662 |
| **0.08** | 60.0 | 76.7 | 80.0 | 83.3 | 0.682 |
| 0.12 | 63.3 | 78.3 | 80.0 | 83.3 | 0.697 |

Decision: default `w = 0.08`, revisit after Phase 5 (score scale will change) and once queries are tagged famous/obscure. Higher weights still improve the headline numbers but let generic blockbusters crowd results.

## Findings
- Removing the title from the embedded text helped. With the title first, word overlap dominated ("hitman" returned Hit Man, "28 days" returned 28 Weeks Later).
- A popularity prior is the biggest single gain so far (MRR 0.504 to 0.682 at w=0.08). People describing a film usually mean the famous one, and it fixes sequel-vs-original confusion (Godfather, Shrek, Gladiator).
- Reranking cannot change recall@50 (same 50 films, new order). Any change in recall across a sweep means the pool is not fixed.
- Scores are no longer cosines after the boost (they exceed 1). Keep raw cosine separately for any "I don't know" threshold.

## Known weaknesses
- **10 of 60 queries (16.7%) never enter the top 50**: Matrix, Arrival, Spirited Away, Star Wars, Infinity War, Die Hard, Mad Max, Virgin Suicides, Superman, The Gift. Cause for the famous ones: TMDB overviews are short promotional blurbs that omit the facts queries use. The Die Hard overview never mentions New York, Germans or Christmas Eve, and the Star Wars one never mentions a farm boy, a rebellion or a space station.
- **The prior hurts new and obscure films.** The Invite (2026) falls from rank 32 (w=0) to 50 (w=0.12); Malena is flat or slightly worse.
- The golden set is mostly famous films, which flatters the popularity prior. Queries are not yet tagged famous/obscure/vibe/detail.

## Next
1. Phase 5: Wikipedia plot sections (via the stored Wikidata id), chunked into a `FilmChunks` table, with the best chunk per film feeding the same rerank. Target: the 10 first-stage misses.
2. Tag queries and add about 15 obscure and vague ones, then hold out a test subset.
3. Retune `w` after Phase 5; consider damping the boost for recent films.
4. Later: hybrid (full-text) search, embedding-model bake-off, LLM query rewriting.

| # | experiment | top-1 | top-5 | top-10 | recall@50 | MRR@10 | verdict |
| 05a | FilmOnly, w=0.08 (exact pool)       | 60.0 | 76.7 | 80.0 | 83.3 | 0.682 |
| 05b | ChunksOnly (Lead+Plot), w=0.08      | 68.3 | 85.0 | 86.7 | 91.7 | 0.757 |
| 05c | Combined (min distance), w=0.08     | 68.3 | 86.7 | 86.7 | 93.3 | 0.764 | kept

//6. 120 golden set

| 06a | FilmOnly w=0.00    | 40.0 | 62.5 | 68.3 | 85.0 | 0.499 |
| 06b | FilmOnly w=0.08    | 45.8 | 65.0 | 71.7 | 85.0 | 0.544 |
| 06c | ChunksOnly w=0.00  | 59.2 | 80.8 | 82.5 | 92.5 | 0.675 |
| 06d | Combined w=0.00    | 60.8 | 82.5 | 84.2 | 93.3 | 0.694 | best; test split 0.702
| 06e | Combined w=0.08    | 51.7 | 75.0 | 80.8 | 93.3 | 0.615 | prior hurts obscure; test 0.433

| 09 | gemma Combined w=0 | 79.2 | 95.0 | 97.5 | 0.856 |
| 09 | gemma Combined w=0.02 | 84.2 | 95.0 | 97.5 | 0.891 |
| 09 | **gemma Combined w=0.04 (chosen)** | **85.8** | **95.8** | 97.5 | **0.902** (tune 0.906, test 0.893) |
| 09 | gemma Combined w=0.08 | 86.7 | 95.8 | 97.5 | 0.902 (test 0.865) |