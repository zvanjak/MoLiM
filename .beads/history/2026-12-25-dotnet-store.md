# 2026-12-25: SQLite store and import in C# (MoLiM-97f.3)

## Done
- `dotnet/Molim.Store`: `TitleFileReader` (text files, also cinemagoer-era and cp1252
  ones), `LibraryStore` (the database), `LibraryImport` (repeatable import, report).
  It embeds `molim_db/schema.sql`, unchanged. The Python code is unchanged.
- `golden/make_library_golden.py` and `golden/check_database.py`, and the tests that
  use them.

## Checked, with made-up data in temporary folders only
- .NET: 105 of 105 passed. Python: 162 passed, 1 slow test deselected.
- 245 data files give the same record and import hash, or the same error, as in Python;
  so do 2 x 1,685 with 3,000 randomly damaged ones. Cultures: invariant, hr-HR, tr-TR.
- 13 import steps (repeat, newer, older, renamed, removed, damaged, id found or lost)
  give the same report and the same rows, ids included.
- C# continues with a database made by Python, and Python with one made by C#: the same
  files again change nothing.
- The library's files, times and names are the same after every import.

## Not checked
- The real library: nothing was run on it.
- Large libraries: no timing was measured. Linux.

## Decisions
- The differences from Python are listed in `dotnet/README.md`.

## Next
- MoLiM-97f.4 (processing, can rename folders) is not started: it waits for the owner.
- `master` is not pushed: that waits for the owner's answer.
