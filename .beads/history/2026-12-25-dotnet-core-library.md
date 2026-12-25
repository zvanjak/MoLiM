# Session Summary - 2026-12-25 (.NET core library)

## Session Overview
- **Focus Area**: First step of the rewrite on .NET 10 (epic MoLiM-97f)

## Completed Work
- [x] MoLiM-97f.1: Core library: folder names and text files

### Details
- `dotnet/Molim.Core` (net10.0): reads and builds folder names, writes the Film
  data, Series data and Season files, and reads Film data back. No code there
  renames, moves or deletes folders.
- `dotnet/golden/make_golden.py` calls the Python functions on made-up examples
  and saves the results as `Molim.Core.Tests/Golden/golden.json`. The Python
  code is unchanged.
- Tests on Windows: .NET 21 passed, each comparison under the invariant, hr-HR
  and tr-TR cultures. Python 3.11.9: 162 passed without the slow one.
- Also compared once with 60,000 random folder names, not kept in the repository.

## Issues Created
- [ ] MoLiM-97f: Rewrite MoLiM on .NET 10 (epic)
- [ ] MoLiM-97f.2: OMDb and TMDb clients and lookup service
- [ ] MoLiM-97f.3: SQLite store and import
- [ ] MoLiM-97f.4: Processing with preview by default
- [ ] MoLiM-97f.5: Command line
- [ ] MoLiM-97f.6: Statistics and reports
- [ ] MoLiM-97f.7: Decide which Python quirks the .NET version keeps

## Decisions
- MoLiM is rewritten in C# on .NET 10. The Python version stays as the reference.
- Two differences on purpose: superscript digits do not stop the parser, and a
  "year" too long for an int is refused. See `dotnet/README.md`.

## Not Checked
- Nothing was run on a real library, and the .NET code only on Windows.
- The slow live lookup test was not run.

## Next Steps
1. MoLiM-97f.2 or MoLiM-97f.3; neither needs the other
2. MoLiM-97f.7 before MoLiM-97f.4
3. The older Python issues that the rewrite replaces are still open
