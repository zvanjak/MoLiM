# 2026-12-25: Statistics in the window (MoLiM-4d2.4, part of MoLiM-4d2.2)

## Done
- The window has two screens, Folders (the start) and Statistics, with Overview, Directors,
  Actors, Sizes and To fix. For all sources, one source or a folder in it; movies, series or
  both. A title opens in Folders, also inside a folder that holds titles, with a way back.
  Any table can be saved as CSV, but not in a source folder.
- "Update from my folders" reads all sources into `library.db` in MoLiM's own folder, with
  progress, Cancel and a list of problems. Nothing runs by itself. A source that is not
  connected keeps its data. After Analyze or Undo the numbers are marked as out of date.
- `Molim.Reports`: genres, titles of a person, sizes with the big files, a scan of the folder
  names, and the check of the prefixes. New commands: `stats genres` and `prefixes`.
- The import can be cancelled, skips recycle bins and names folders without titles.
- An undo in a folder inside a source now shows that folder.

## Python's folderUnderscoreStatistics
Its zzz check does work: run on made-up folders, it reports "zzz_" with 6.0 or more. What it
leaves out is a title below 6 without "zzz_". The C# check reports that too. The golden file
has the answers of the Python function for 48 names.

## Checked, with made-up data in temporary folders
- .NET: 353 of 353 passed, 27 of them new. Python: 162 passed, 1 slow test deselected.
- The real windows, light and dark, also at 960 x 540. 5000 titles: first update 3.4 s, later
  1.3 s, each page below 0.2 s. The program itself started on an empty data folder and closed.

## Not checked
- A real library, a network share, and clicking by hand.

## Without a C# version
- `folderReapplyUnderscoreRating` (renames wrong prefixes), `folderRecheckDataWithIMDB` and
  `rootFolderRecheckDataWithIMDB` (titles without an id), `reprocessFolderIMDBData` (fresh data
  for known ids), `copyDirectors` (it only prints the titles of each director in a folder).

## Not in the window
- Ratings by folder side by side (`stats ratings` has them), the lists of chosen directors and
  actors (the settings file for the commands has them), and the choice of another database.
- The commit is not pushed: that waits for the owner's answer.
