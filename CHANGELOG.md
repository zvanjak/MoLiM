# Changelog

What is new in MoLiM's window. The version is in `dotnet/Molim.Desktop/Molim.Desktop.csproj`.

## 1.0.1 - 2026-12-26

- A whole drive, a mapped network drive or a network share now works like any other source: Analyze, Undo and Update
  titles. Before, MoLiM only showed what is in it. The drive where Windows is installed stays protected, and folders of
  Windows and of network disks, such as the recycle bin, are not shown.
- When a drive goes away in the middle of a change, MoLiM stops and says so, and Undo finds out how far it came.
- A mapped drive and its network path count as one place, and a source is not added twice under both names.
- When Analyze is not available, its tooltip says why. That a folder with the same name is in the way is also shown on
  the right.

## 1.0.0 - 2026-12-25

The first version with a setup. It is the new MoLiM in C#; the Python version stays in the repository.

- Source folders with their movies and series. Analyze looks a title up, shows it and asks before anything changes.
- Update titles: fix prefixes, find missing IMDb ids and refresh old ratings, with a preview.
- Undo for every change, one title or a whole run.
- Statistics: ratings, decades, genres, directors, actors, sizes, and what needs fixing.
- API keys can be entered in the window. They are kept encrypted for the Windows user.
- One MoLiM for each data folder: starting it again shows the open window.
