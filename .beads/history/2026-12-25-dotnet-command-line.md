# 2026-12-25: Command line in C# (MoLiM-97f.5)

## Done
- `dotnet/Molim.Cli`: the program `molim` with `movies`, `series` (preview, `--apply`,
  `--plan`, `--log`) and `import --db`. No command has a default folder.
- The commands are described in `dotnet/README.md`. The Python code is unchanged.

## Checked, with made-up data in temporary folders, without the network
- .NET: 221 of 221 passed. Python: 162 passed, 1 slow test deselected.
- Exit codes, wrong use, roots, missing keys, a saved plan, and that errors never show
  the keys. Python opens the database that the program wrote and changes nothing in it.
- The built program itself: an empty preview, an import, wrong use, missing keys.

## Not checked
- The real library: nothing was run on it, not even a preview.
- The built program with real lookups or a real apply: tests cover these with fixed
  answers.

## Next
- MoLiM-97f.6 (statistics, also the `stats` and `search` commands named in .5) and
  MoLiM-okc (recheck, refresh by id, rating prefix). Not started.
- The commits of .4 and .5 are not pushed: that waits for the owner's answer.
