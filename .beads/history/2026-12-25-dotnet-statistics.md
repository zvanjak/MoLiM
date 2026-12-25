# 2026-12-25: Statistics, reports and search in C# (MoLiM-97f.6)

## Done
- `dotnet/Molim.Reports` and the commands `stats` (ratings, decades, directors, actors,
  missing, sizes), `unprocessed` and `search`, as table, JSON or CSV. All only read; the
  database is opened read-only and never made.
- A settings file replaces the lists in `myFolders.py`. Only an example with made-up
  paths is in Git; `molim.settings.json` is ignored.
- Redirected output of `molim` is UTF-8. Before, the console's code page turned "ž"
  into "z" in it.
- Two older tests passed roots of real drives to the program and relied on its refusal.
  Now they check only the text of the path, or use a share that cannot exist.

## Checked, with made-up data in temporary folders
- .NET: 280 of 280 passed. Python: 162 passed, 1 slow test deselected.
- Rating bands, folders without data, decades, directors, actors, genres and sizes are
  the same as from the Python functions, for 120 titles and three times 500 titles,
  under three cultures.
- No report changes the library or the database. The built program was tried too.

## Not checked
- The real library and its database: nothing was run on them.
- The lists of directors and actors in `MoLiM.py` itself, which holds real paths. The
  comparison uses the same functions and the same average.
- Opening a CSV file in Excel.

## Next
- MoLiM-okc (recheck, refresh by id, rating prefix), and a window: not started.
- The commits of .6 are not pushed: that waits for the owner's answer.
