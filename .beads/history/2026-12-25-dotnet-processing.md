# 2026-12-25: Processing with preview by default in C# (MoLiM-97f.4)

## Done
- `dotnet/Molim.Processing`: `LibraryPlanner` (the preview, only reads), `ProcessingPlan`
  (can be saved and loaded), `PlanApplier` (does the plan, without lookups) and a log of
  every change, enough to undo a run.
- `golden/make_processing_golden.py`. The Python code is unchanged.

## Checked, with made-up data in temporary folders and fixed lookup answers
- .NET: 176 of 176 passed. Python: 162 passed, 1 slow test deselected.
- A movie library (14 new names, loose files, subtitles) and a series library (5 new
  names) end with the same folders and files as in Python, byte for byte. Cultures:
  invariant, hr-HR, tr-TR.
- Preview changes nothing; name collisions; forbidden characters; long paths; files in
  use; changes after the preview; applying twice; undoing a run from its log.

## Not checked
- The real library: nothing was run on it, not even a preview. A real network share.

## Decisions
- The differences from Python are listed in `dotnet/README.md`.
- Rechecking processed folders, refreshing by IMDb id and reapplying the rating prefix
  are not in this step; they have an issue of their own.
