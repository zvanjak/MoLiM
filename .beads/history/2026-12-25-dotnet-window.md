# 2026-12-25: The window, first version (MoLiM-4d2.1, .5, .6)

## Done
- `dotnet/Molim.ViewModels` and `dotnet/Molim.Desktop` (WPF): source folders on the left,
  the contents of the selected one, details from its text file, a filter for those without
  a title, light and dark theme.
- Analyze for one title: lookup in the background with Stop, what was found, the new name
  and the steps; correct and look again; OK does that plan with the existing `PlanApplier`
  and its log. OK is not the default button.
- `LibraryPlanner.PlanOneAsync` and `LibraryContents` in `Molim.Processing`; the choice of
  the lookup services moved from `Molim.Cli` to `Molim.Core`, so both programs share it.
- `dotnet/Molim.Screenshots` makes the pictures in `docs/screenshots`.

## Checked, with made-up data in temporary folders
- .NET: 300 of 300 passed, 20 of them new for the window. Python: 162 passed, 1 slow test
  deselected.
- The real windows, light and dark, also at 960 x 540 (a full HD screen at 200%). Enter in
  the list opened the dialog, and its OK command renamed the made-up title.
- 5000 titles are shown and sorted in well under a second, with only the visible rows made.
- The built program started on an empty data folder and closed normally.

## Not checked
- A real library, a real lookup with the keys, a network share, and a real poster.
- By hand: mouse clicks, the folder dialog, a screen reader, and a screen really set to 200%.

## Next
- Open for later: import screen (.2), whole-folder preview (.3), statistics (.4), search over
  the database (.7).
- The commits of the window are not pushed: that waits for the owner's answer.
