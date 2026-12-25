# MoLiM on .NET 10

The new version of MoLiM, in C#. The Python version in the folder above is the
reference: folder names and text files must stay the same, byte for byte.

- `Molim.Core`: folder names and the text files. No user interface, nothing that
  works only on Windows, and no code that renames, moves or deletes folders.
- `Molim.Core.Tests`: compares `Molim.Core` with `Golden/golden.json`, also under
  the Croatian and Turkish cultures.
- `golden/make_golden.py`: makes `golden.json` by calling the Python functions on
  made-up examples. It never touches a real library.

```powershell
dotnet test dotnet\Molim.slnx
.venv\Scripts\python dotnet\golden\make_golden.py
```

To compare many more random folder names, write to another file and test with it:

```powershell
.venv\Scripts\python dotnet\golden\make_golden.py --fuzz 20000 --seed 2 --output $env:TEMP\golden2.json
$env:MOLIM_GOLDEN = "$env:TEMP\golden2.json"; dotnet test dotnet\Molim.slnx; $env:MOLIM_GOLDEN = $null
```

## Where C# differs from Python on purpose

- A name with superscript digits as a four-digit part ("Film.²⁰¹².x") stops the
  Python version with an error. Here the part is ordinary text.
- A "year" too long for an `int` is refused as not a year.
- The latest plausible year and the "Saved on" date are passed in, not read from
  the clock.
