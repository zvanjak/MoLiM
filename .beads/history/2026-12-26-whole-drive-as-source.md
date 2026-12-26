# Session Summary - 2026-12-26: a whole drive as a source (MoLiM-peq)

## Completed Work
- [x] The root of a drive, a mapped drive or a share is an ordinary source: Analyze, Undo, Update titles
- [x] `Roots` in Molim.Core: what is a root, the drive of Windows, system folders, a mapped drive and its share
- [x] A drive that goes away: the run stops, the log says "unsure", and Undo looks at the disk
- [x] The Analyze button says why it is not available
- [x] Version 1.0.1

## Decisions
- Only the drive of Windows stays refused. In a root, hidden folders and exactly named system folders are left out.
  A folder that has only the System attribute is shown, because Windows sets it on folders with an icon of their own.
- The commands apply only a saved plan to a root.
- The log has the network share of a mapped drive. Undo refuses when the letter belongs to another one.
- Two server names for one computer cannot be told apart, and MoLiM says so.

## Checked
- .NET and Python tests, all in temporary folders with a pretended root, share and lost drive. Pictures of the window.

## Not checked
- A real mapped drive or share, and a real lost connection. The setup 1.0.1 was built and not installed.
