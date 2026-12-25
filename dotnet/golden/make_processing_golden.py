"""Make the golden data for processing: what the Python version previews and does to made-up libraries.

    .venv\\Scripts\\python dotnet\\golden\\make_processing_golden.py

Runs processing.py on folders in a temporary folder, with fixed answers in place
of the lookups, and saves the folders before and after. Uses no real library,
no network and no API keys.
"""
import argparse
import base64
import contextlib
import io
import json
import os
import tempfile
from pathlib import Path

import make_golden as mg  # also puts the repository on sys.path and fixes "today"

import imdbAccess
import processing

DEFAULT_OUTPUT = mg.ROOT / "dotnet" / "Molim.Core.Tests" / "Golden" / "processing.json"

MOVIE_LIBRARY = [
    "Heat.1995.1080p/heat.mkv", "Heat.1995.1080p/Subs/heat.hr.srt", "Čuvar.šume.žđć.1985/film.avi", "千と千尋.2001.1080p/a.mkv",
    "1917.2019.1080p/a.mkv", "Bad_Film_2003/", "Middling-2010/", "Great (2008) [1080p]/x.nfo", "Unknown.Film.2005/a.mkv",
    "No year here/a.mkv", "Miniseries.S01.1080p/a.mkv", "M.A.S.H.1970/", "Empty.Answers.2011/",
    "_Done  (1999) IMDB-7.5 Drama CAST - X/Film data - Done (1999).txt", "IMDB list/a.txt",
    # Loose files
    "Loose.One.2012.mkv", "Loose.One.2012.srt", "Loose.One.2012.en.srt", "Loose.One.2012.nfo", "Loose.Two.2013.MP4", "Loose.Unknown.2014.avi",
    "Two.Parts.2015.mkv", "Two.Parts.2015.mp4", "Holiday video.mov", "Loose IMDB clip.mkv", "readme.txt", "poster.jpg", ".mkv", "Žaba.2016.ts",
]
MOVIES = {
    ("Heat", 1995): {}, ("Čuvar šume žđć", 1985): dict(rating=7.4, year=1985), ("千と千尋", 2001): dict(rating=9.0, year=2001),
    ("1917", 2019): dict(year=2019, rating=8.2, top250rank=120), ("Bad Film", 2003): dict(rating=5.9, year=2003, genres="Horror, "),
    ("Middling", 2010): dict(rating=6.0, year=2010), ("Great", 2008): dict(rating=10.0, year=2008, cast_leads="Robert Primjer Jr."),
    ("Miniseries", 0): dict(year=2020, plot="Two\nlines."), ("M A S H", 1970): dict(year=1970, plot=None),
    ("Empty Answers", 2011): {**mg.BLANK_MOVIE, "year": 2011},
    ("Loose One", 2012): dict(year=2012), ("Loose Two", 2013): dict(year=2013, rating=7.0), ("Two Parts", 2015): dict(year=2015),
    ("Žaba", 2016): dict(year=2016, rating=6.9),
}
SERIES_LIBRARY = [
    "Andor.S01.1080p/Andor.S01E01.mkv", "Andor.S01.1080p/Andor.S01E02.mkv", "Čuvari/a.mkv", "1923/a.mkv", "Show.2018.S02/a.mkv", "Not Found/a.mkv",
    "___Done  (2008, 5 seasons) IMDB-9.5 Drama CAST - X/Season 1.txt", "Loose.Series.S01.mkv", "notes.txt",
]
SERIES = {
    "Andor": mg.SERIES[3], "Čuvari": {**mg.SERIES[5], "name": "Čuvari"}, "1923": mg.SERIES[4], "Show": mg.series(name="Show", rating=5.0, year=2018),
    "Loose Series": mg.series([mg.season(1, mg.episode("Only"))], name="Loose Series", year=2020, num_seasons=1, rating=9.9),
}


def fetch_movie(name, year):
    values = MOVIES.get((name, year))
    if values is None:
        out = mg.make_movie(mg.movie())
        out.name = ""
        return out
    return mg.make_movie(movie_values(name, year))


def movie_values(name, year):
    return mg.movie(**{**dict(imdb_name=name), **MOVIES[name, year], "name": name})


def fetch_series(name):
    out = mg.make_series(SERIES.get(name) or mg.series())
    if name not in SERIES:
        out.name = ""
    return out


def tree(folder):
    """Every path with its content; None for a folder."""
    return {p.relative_to(folder).as_posix(): base64.b64encode(p.read_bytes()).decode("ascii") if p.is_file() else None
            for p in sorted(folder.rglob("*"))}


def run(process, library, root, name):
    folder = Path(root) / name
    folder.mkdir()
    for path in library:
        target = folder / path
        if path.endswith("/"):
            target.mkdir(parents=True)
        else:
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(path.encode())
    before = tree(folder)
    planned = process(str(folder), dry_run=True)
    assert tree(folder) == before
    process(str(folder))
    return {"before": before, "planned": planned, "after": tree(folder)}


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--output", type=Path, default=DEFAULT_OUTPUT)
    options = parser.parse_args()
    if os.name != "nt":
        parser.error("run this on Windows, for the names and line endings")
    imdbAccess.fetchMovieData, imdbAccess.fetchSeriesData = fetch_movie, fetch_series
    with tempfile.TemporaryDirectory() as root, contextlib.redirect_stdout(io.StringIO()):
        golden = {
            "today": mg.TODAY,
            "movies": {**run(processing.processFolder, MOVIE_LIBRARY, root, "movies"),
                       "lookups": [{"year": year, "data": mg.for_json(movie_values(name, year))} for name, year in MOVIES]},
            "series": {**run(processing.processSeriesFolder, SERIES_LIBRARY, root, "series"),
                       "lookups": [{"year": 0, "data": mg.for_json(values)} for values in SERIES.values()]},
        }
    options.output.write_text(json.dumps(golden, indent=1, ensure_ascii=True) + "\n", encoding="ascii", newline="\n")
    print({k: len(golden[k]["planned"]) for k in ("movies", "series")}, options.output.stat().st_size, "bytes")


if __name__ == "__main__":
    main()
