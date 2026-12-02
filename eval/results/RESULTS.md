# Results log (60 queries, nomic-embed-text, K=50 pool)

| # | experiment | top-1 | top-5 | top-10 | recall@50 | MRR@10 | verdict |
|---|---|---|---|---|---|---|---|
| 00 | baseline: title/year first in embedded text | 31.7 | 60.0 | 66.7 | 76.7 | 0.435 | worst on every metric (tied on recall@50 with 01a) |
| 01a | title/year last | 38.3 | 65.0 | 68.3 | 76.7 | 0.483 | best top-5 of the three, lowest recall@50 |
| 01b | **no title/year in embedded text** | 40.0 | 61.7 | 68.3 | 83.3 | 0.504 | **kept**: best recall@50 and MRR. Title/year stay in columns for display, filters and lexical search |
| 02a | + popularity rerank, w=0.01 | 43.3 | 68.3 | 73.3 | 83.3 | 0.543 | |
| 02b | w=0.02 | 51.7 | 71.7 | 78.3 | 83.3 | 0.605 | |
| 02c | **w=0.04** | 53.3 | 76.7 | 78.3 | 83.3 | 0.632 | best so far, still rising: sweep 0.06 / 0.08 / 0.12 |

## Notes
- Rerank = top-50 by cosine, then `score + w * log10(vote_count)`. It reorders only the pool, so recall@50 cannot change.
- 10 of 60 queries (16.7%) miss the top 50 entirely (Matrix, Arrival, Spirited Away, Star Wars, Infinity War, Die Hard, Mad Max, Virgin Suicides, Superman, The Gift): first-stage failures. Candidates: Wikipedia plot text, better embedding model, hybrid search.
- Golden set is skewed to famous films, which flatters the popularity prior. Tag queries famous/obscure and re-check.
- N=60: one query = 1.7 points. Differences under about 3 points are noise.