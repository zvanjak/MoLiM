# Library database

`scripts/migrate_to_db.py` collects the text files MoLiM writes next to each
title into one SQLite file:

```powershell
python scripts/migrate_to_db.py --db molim.db "Z:\Movies\FILMOVI"
```

- It searches all subfolders for `Film data - *.txt`, `Series data - *.txt`
  and the `Season N.txt` files beside them.
- The library is only read. No file or folder is changed, moved or renamed.
- It can be run again at any time. Titles are matched by IMDb ID, so nothing
  is duplicated.
- Exit code: 0 when all is imported, 1 when some files could not be read
  (they are listed), 2 when nothing was done.

## What a repeated import does

| Situation | Result |
|---|---|
| Same data as before | Nothing changes |
| Text file saved on the same or a later date, with new data | The title is updated |
| Text file older than what is stored | Stored data is kept |
| Same movie in several folders | One movie, several rows in `movie_files`; the newest copy supplies the data |
| Folder renamed or removed | Its `movie_files` row is replaced or removed; the movie stays |
| No data files at all under a folder | Its locations are kept, since the drive may be offline |
| File without an IMDb ID | Matched by name and year, and listed in the output |
| Damaged file | Listed in the output; stored data is kept |

## Using it from another program

The layout is defined by [`molim_db/schema.sql`](../molim_db/schema.sql), which
is plain SQL. A .NET program can create or read the same file with
`Microsoft.Data.Sqlite`.

- `imdb_id` (`tt0113277`) is the key to use outside the database. The integer
  `id` columns are internal. `imdb_id` is NULL if MoLiM never found one.
- NULL means unknown; 0 is not used for that.
- `PRAGMA user_version` is the schema version. `PRAGMA application_id` marks the
  file as a MoLiM library.
- Run `PRAGMA foreign_keys = ON` on every connection before writing.
- `import_hash` belongs to the import. Leave it as it is.

Most voted movies that are on disk:

```sql
SELECT imdb_id, name, year, rating, votes
FROM movies
WHERE EXISTS (SELECT 1 FROM movie_files f WHERE f.movie_id = movies.id)
ORDER BY votes DESC;
```

Average rating per director:

```sql
SELECT p.name, count(*) AS movies, round(avg(m.rating), 2) AS average
FROM people p
JOIN movie_people mp ON mp.person_id = p.id AND mp.role = 'director'
JOIN movies m ON m.id = mp.movie_id
GROUP BY p.id
ORDER BY average DESC;
```

Highest worldwide gross:

```sql
SELECT m.name, b.amount, b.currency
FROM movie_box_office b JOIN movies m ON m.id = b.movie_id
WHERE b.kind = 'gross_worldwide'
ORDER BY b.amount DESC;
```

## Covers

MoLiM's window adds two tables that are not in `schema.sql`. The Python version does not use them and does not
mind them, so the schema version stays 1. They are made with the first cover; a library that already has titles is
copied to `backups/library.before-covers-<time>.db` first. An import never touches them.

| `covers` | |
|---|---|
| `imdb_id` | the key, `tt` and digits; the title may not be in the library (yet) |
| `kind` | `movie` or `series` |
| `image` | the JPEG or PNG file, 342 pixels wide; `NULL` when TMDb had none |
| `width`, `height`, `source_url` | of the picture |
| `fetched_at` | UTC; the terms of TMDb allow 6 months, so older ones are deleted |

| `cover_files` | |
|---|---|
| `sha256`, `imdb_id` | the key: the hash of a `cover.jpg` that MoLiM wrote in the folder of that title |
| `fetched_at` | when TMDb sent the picture, UTC |

A `cover.jpg` whose hash is not here is somebody's own, and MoLiM never changes it.

A cover takes about 50 KB, so 1,000 titles take about 50 MB.

## Limits that come from the text files

- People are stored by name only, so two people with the same name become one.
- Season files do not number their episodes. `episode_number` is the position
  in the file.
- Files from the OMDb version have one box office figure, the US and Canada
  gross (`gross_domestic`). Older files can also have a budget and a worldwide
  gross.
- Votes are stored as written. Files saved while cinemagoer inflated vote
  counts tenfold (late 2025) keep the wrong number until they are refreshed.
