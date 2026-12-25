# MoLiM on .NET 10

The new version of MoLiM, in C#. The Python version in the folder above is the
reference: folder names and text files must stay the same, byte for byte.

- `Molim.Core`: folder names, the text files, and in `Lookup/` the OMDb and TMDb
  clients with their cache. No user interface, nothing that works only on Windows,
  and no code that renames, moves or deletes folders.
- `Molim.Core.Tests`: compares `Molim.Core` with the files in `Golden/`, also under
  the Croatian and Turkish cultures. Needs no network and no API keys.
- `golden/make_golden.py` and `golden/make_lookup_golden.py`: make those files by
  calling the Python functions on made-up examples. They never touch a real
  library, the network or the real cache.

```powershell
dotnet test dotnet\Molim.slnx
.venv\Scripts\python dotnet\golden\make_golden.py
.venv\Scripts\python dotnet\golden\make_lookup_golden.py
```

To compare many more random folder names, write to another file and test with it:

```powershell
.venv\Scripts\python dotnet\golden\make_golden.py --fuzz 20000 --seed 2 --output $env:TEMP\golden2.json
$env:MOLIM_GOLDEN = "$env:TEMP\golden2.json"; dotnet test dotnet\Molim.slnx; $env:MOLIM_GOLDEN = $null
```

The same for lookups: `make_lookup_golden.py --damaged 1500 --seed 2 --output ...`
and `MOLIM_LOOKUP_GOLDEN`.

## API keys

`ApiKeys.Load` takes `OMDB_API_KEY` and `TMDB_API_KEY` from the environment, or
else from a `.env` file. The keys are part of the addresses that the clients call,
so never log a request address, and do not make the `HttpClient` with
`IHttpClientFactory` while its own logging is on.

## Where C# differs from Python on purpose

- A name with superscript digits as a four-digit part ("Film.²⁰¹².x") stops the
  Python version with an error. Here the part is ordinary text.
- A "year" too long for an `int` is refused as not a year.
- The latest plausible year and the "Saved on" date are passed in, not read from
  the clock.

In the lookups:

- API keys are removed from error messages and logs. The Python version puts the
  whole address, with the key, into both when the network fails.
- OMDb is called over https, not http.
- A failed lookup returns null, not an object with an empty name.
- A cached movie is not taken for a series, or the other way round.
- When a service asks for a long wait before the next attempt, C# waits a minute at
  most. The Python version waits up to six hours.
- A series without a title finds nothing, where the Python version stops with an
  error. The id "tt" finds nothing, where the Python version asks for `tt0000000`.
