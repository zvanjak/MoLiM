"""Make the golden data for the lookups: what the Python MovieDataService asks and returns.

Runs the real clients and service of molim_data with made-up answers instead of
the network, and saves the requests, the results and the cache files. The C#
tests replay the same answers and must get the same.

    .venv\\Scripts\\python dotnet\\golden\\make_lookup_golden.py

Uses no network, no API keys and no real cache. The answers are the ones of
tests/fixtures, also with fields left out or damaged.
"""
import argparse
import copy
import io
import json
import logging
import random
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))

from dotenv import dotenv_values  # noqa: E402

import imdbAccess  # noqa: E402
from molim_data import MovieDataService, OMDbClient, TMDbClient  # noqa: E402
from molim_data import movie_data_service as mds  # noqa: E402
from molim_data.omdb_client import OMDB_URL  # noqa: E402
from molim_data.tmdb_client import TMDB_URL  # noqa: E402
from tests import fixtures as fx  # noqa: E402

DEFAULT_OUTPUT = ROOT / "dotnet" / "Molim.Core.Tests" / "Golden" / "lookup.json"
KEYS = ("apikey", "api_key")


class Session:
    """Answers by path. A path without an answer gives a 404 with an empty object."""

    def __init__(self, answers):
        self.answers = answers
        self.requests = []

    def get(self, url, params=None, timeout=None):
        path = "omdb" if url == OMDB_URL else url.removeprefix(TMDB_URL)
        self.requests.append({"path": path, "query": {k: v for k, v in params.items() if k not in KEYS}})
        status, body = self.answers.get(path, (404, {}))
        return fx.FakeResponse(status, None if isinstance(body, str) else body, text=body if isinstance(body, str) else None)


def fields_of(data, names):
    values = {k: getattr(data, k) for k in names}
    values["movieID"] = str(values["movieID"])
    values["runtime"] = str(values["runtime"])
    values["rating"] = str(values["rating"])
    return values


def result_of(data):
    if data.name == "":
        return None
    if not hasattr(data, "seasons_list"):
        return {"name": data.name, **fields_of(data, mds._MOVIE_FIELDS)}
    out = {"name": data.name, **fields_of(data, mds._SERIES_FIELDS), "seasons": []}
    for season in data.seasons_list:
        made = {k: getattr(season, k) for k in mds._SEASON_FIELDS}
        made["episodes"] = [{k: getattr(e, k) for k in mds._EPISODE_FIELDS} for e in season.episodes_list]
        for episode in made["episodes"]:
            episode["rating"] = str(episode["rating"])
        out["seasons"].append(made)
    return out


CALLS = {
    "findMovie": lambda a: imdbAccess.fetchMovieData(a["title"], a["year"]),
    "getMovie": lambda a: imdbAccess.fetchMovieDataByMovieID(a["title"], a["id"]),
    "findSeries": lambda a: imdbAccess.fetchSeriesData(a["title"]),
    "getSeries": lambda a: imdbAccess.fetchSeriesDataByMovieID(a["title"], a["id"]),
}


def in_json(answers):
    return {p: {"status": s, "body": b if isinstance(b, str) else json.dumps(b)} for p, (s, b) in answers.items()}


def run(name, call, args, answers):
    """One scenario, called twice: the second time the cache may answer."""
    with tempfile.TemporaryDirectory() as folder:
        cache = Path(folder) / "cache"
        session = Session(answers)
        options = dict(session=session, throttle_seconds=0, retries=0)
        imdbAccess._service = MovieDataService(omdb=OMDbClient("k", **options), tmdb=TMDbClient("k", **options), cache_dir=cache)
        try:
            first = result_of(CALLS[call](args))
        except Exception as exc:  # Python stops here; the C# test says what happens instead
            return {"name": name, "call": call, **args, "error": type(exc).__name__, "answers": in_json(answers)}
        count = len(session.requests)
        second = result_of(CALLS[call](args))
        return {
            "name": name, "call": call, **args,
            "answers": in_json(answers),
            "requests": session.requests[:count], "result": first,
            "requestsAgain": session.requests[count:], "resultAgain": second,
            "cache": {p.name: p.read_text(encoding="utf-8") for p in sorted(cache.glob("*"))} if cache.exists() else {},
        }


def change(payload, **fields):
    return {**copy.deepcopy(payload), **fields}


def movie_answers(omdb=None, find=None, tmdb=None, **more):
    return {
        "omdb": (200, omdb or fx.omdb_movie_matrix()), "/find/tt0133093": (200, find or fx.tmdb_find_movie()),
        "/find/tt99999991": (200, {"movie_results": [{"id": 603}]}),
        "/search/movie": (200, fx.tmdb_search_movie_results()), "/movie/603": (200, tmdb or fx.tmdb_movie_matrix()), **more}


def series_answers(omdb=None, tmdb=None, **more):
    return {
        "omdb": (200, omdb or fx.omdb_series_breaking_bad()),
        "/find/tt0903747": (200, {"movie_results": [], "tv_results": [{"id": 4242}]}),
        "/search/tv": (200, {"results": [{"id": 4242}, {"id": 1}]}), "/tv/4242": (200, tmdb or fx.tmdb_tv_two_seasons()),
        "/tv/4242/season/1": (200, fx.tmdb_season_payload(1, episodes=2)),
        "/tv/4242/season/2": (200, fx.tmdb_season_payload(2, episodes=3)), **more}


CROATIAN = dict(
    title="Čuvar šume žđć", original_title="千と千尋", overview="Šuma i „đak” – <b>&amp;</b> 'x' + 🎬\nDrugi red.",
    genres=[{"name": "Obiteljski"}, {"name": ""}, {"id": 1}, "x"], spoken_languages=[{"name": "Hrvatski"}],
    credits={"cast": [{"name": "Žarko Žarić"}, {"name": None}, {"character": "x"}, {"name": "Žarko Žarić"}],
             "crew": [{"name": "Đuro Đurić", "job": "Director"}, {"name": "Đuro Đurić", "job": "Co-Producer"},
                      {"name": "Ana Anić", "job": "Screenplay", "department": "Writing"}, {"job": "Producer"}]})


def scenarios():
    matrix, bad = fx.omdb_movie_matrix(), fx.omdb_series_breaking_bad()
    failed = {"omdb": (200, fx.omdb_not_found())}
    movie = dict(title="The Matrix", year=1999)
    show = dict(title="Breaking Bad")
    find_movie = [
        ("both", movie_answers()), ("not at OMDb", movie_answers() | failed),
        ("nowhere", failed), ("OMDb 401", movie_answers() | {"omdb": (401, {})}),
        ("OMDb key in body", movie_answers(omdb=fx.omdb_invalid_key())),
        ("OMDb no key", movie_answers(omdb={"Response": "False", "Error": "No API key provided."})),
        ("OMDb other error", movie_answers(omdb={"Response": "False", "Error": "Too many results."})),
        ("OMDb error without text", movie_answers(omdb={"Response": "False"})),
        ("OMDb incorrect id", movie_answers(omdb={"Response": "False", "Error": "Incorrect IMDb ID."})),
        ("OMDb 500", movie_answers() | {"omdb": (500, {})}), ("OMDb not JSON", movie_answers() | {"omdb": (200, "<html>")}),
        ("OMDb 403", movie_answers() | {"omdb": (403, {})}),
        ("TMDb 401", movie_answers() | {"/find/tt0133093": (401, {})}),
        ("TMDb 403 at search", movie_answers() | failed | {"/search/movie": (403, {})}),
        ("TMDb 500", movie_answers() | {"/find/tt0133093": (500, {})}),
        ("TMDb not JSON", movie_answers() | {"/movie/603": (200, "oops")}),
        ("TMDb find empty", movie_answers(find=fx.tmdb_find_empty())),
        ("TMDb find 404", movie_answers() | {"/find/tt0133093": (404, {})}),
        ("TMDb find gives a series", movie_answers(find=fx.tmdb_find_tv())),
        ("TMDb movie 404", movie_answers() | {"/movie/603": (404, {})}),
        ("TMDb nothing at all", {"omdb": (200, matrix), "/search/movie": (200, fx.tmdb_search_empty())}),
        ("unrated", movie_answers(omdb=fx.omdb_movie_unrated_new_release(), tmdb=fx.tmdb_movie_unrated())),
        ("rating but no votes", movie_answers(omdb=change(matrix, imdbVotes="N/A"))),
        ("votes but no rating", movie_answers(omdb=change(matrix, imdbRating="N/A"))),
        ("nobody voted", movie_answers(omdb=change(matrix, imdbRating="N/A"), tmdb=change(fx.tmdb_movie_matrix(), vote_average=0))),
        ("whole rating", movie_answers(omdb=change(matrix, imdbRating="8"))),
        ("whole TMDb rating", movie_answers(omdb=change(matrix, imdbRating="N/A"), tmdb=change(fx.tmdb_movie_matrix(), vote_average=8))),
        ("no id", movie_answers(omdb=change(matrix, imdbID=None))),
        ("other letters", movie_answers(omdb=change(matrix, Title="Čuvar šume – žđć", Plot="N/A", Language="N/A", Country=""),
                                        tmdb=change(fx.tmdb_movie_matrix(), **CROATIAN))),
        ("long runtime", movie_answers(omdb=change(matrix, Runtime="1,020 min"))),
        ("odd runtime", movie_answers(omdb=change(matrix, Runtime="2 h 16 min"))),
        ("runtime capitals", movie_answers(omdb=change(matrix, Runtime=" 136 MIN "))),
    ]
    out = [(n, "findMovie", movie, a) for n, a in find_movie]
    out += [
        ("no year", "findMovie", dict(title="The Matrix", year=0), movie_answers()),
        ("no year, not at OMDb", "findMovie", dict(title="The Matrix", year=0), movie_answers() | failed),
        ("spaces after", "findMovie", dict(title="The Matrix  ", year=1999), movie_answers()),
        ("only spaces", "findMovie", dict(title="  ", year=1999), movie_answers()),
        ("no title", "findMovie", dict(title="", year=1999), movie_answers()),
        ("odd title", "findMovie", dict(title="Čuvar & šume + 100%? #1=/x 🎬", year=1999), movie_answers() | failed),
    ]
    out += [(f"id {i!r}", "getMovie", dict(title="The Matrix", id=i), movie_answers())
            for i in ("tt0133093", "0133093", "133093", "tt133093", "TT0133093", " tt0133093 ", None, "", "0", "abc", "tt", "tt10133093")]
    out += [
        ("id without a title", "getMovie", dict(title="", id="tt0133093"), movie_answers()),
        ("id not at OMDb", "getMovie", dict(title="The Matrix", id="tt0133093"), movie_answers() | failed),
    ]
    specials = change(fx.tmdb_season_payload(1, episodes=2), air_date=None, overview="", name=None)
    specials["episodes"][0].update(vote_average=7.25, air_date="", overview=None, runtime=None, name=None)
    specials["episodes"][1].update(vote_average=8, vote_count=None, air_date="2020")
    find_series = [
        ("both", series_answers()), ("not at OMDb", series_answers() | failed), ("nowhere", failed),
        ("OMDb 401", series_answers() | {"omdb": (401, {})}),
        ("one season fails", series_answers() | {"/tv/4242/season/1": (500, {})}),
        ("all seasons fail", series_answers() | {"/tv/4242/season/1": (404, {}), "/tv/4242/season/2": (401, {})}),
        ("odd season", series_answers() | {"/tv/4242/season/1": (200, specials)}),
        ("empty season", series_answers() | {"/tv/4242/season/2": (200, {"season_number": 2})}),
        ("origin country", series_answers(omdb=change(bad, Country="N/A"),
                                          tmdb=change(fx.tmdb_tv_two_seasons(), production_countries=[], origin_country=["US", "HR"]))),
        ("no seasons", series_answers(tmdb=change(fx.tmdb_tv_two_seasons(), number_of_seasons=None))),
        ("unrated", series_answers(omdb=change(bad, imdbRating="N/A", imdbVotes="N/A", Runtime="N/A", Year="N/A"))),
        ("running", series_answers(omdb=change(bad, Year="2022\u2013"))), ("year with a hyphen", series_answers(omdb=change(bad, Year="2008-"))),
        ("TMDb find gives a movie", series_answers() | {"/find/tt0903747": (200, fx.tmdb_find_movie())}),
        ("TMDb down", series_answers() | {"/find/tt0903747": (503, {})}),
    ]
    out += [("series, " + n, "findSeries", show, a) for n, a in find_series]
    out += [
        ("series by id", "getSeries", dict(title="Breaking Bad", id="903747"), series_answers()),
        ("series, bad id", "getSeries", dict(title="Breaking Bad", id="garbage"), series_answers()),
        ("series, no title", "findSeries", dict(title=" "), series_answers()),
    ]
    return out


def damage(payload, rng):
    """The payload with some fields left out or made empty, as the services do with what they do not know."""
    out = copy.deepcopy(payload)
    for key in list(out):
        if key == "Response" or rng.random() > 0.25:
            continue
        choice = rng.randrange(3)
        if choice == 0:
            del out[key]
        elif choice == 1:
            out[key] = None
        else:
            out[key] = "" if isinstance(out[key], str) else [] if isinstance(out[key], list) else None
    return out


def damaged_scenarios(count, seed):
    rng = random.Random(seed)
    for number in range(count):
        if number % 2:
            yield (f"damaged {number}", "findMovie", dict(title="The Matrix", year=1999),
                   movie_answers(omdb=damage(fx.omdb_movie_matrix(), rng), tmdb=damage(fx.tmdb_movie_matrix(), rng)))
        else:
            season = damage(fx.tmdb_season_payload(1, episodes=3), rng)
            season["episodes"] = [damage(e, rng) for e in season.get("episodes") or []]
            yield (f"damaged {number}", "findSeries", dict(title="Breaking Bad"),
                   series_answers(omdb=damage(fx.omdb_series_breaking_bad(), rng), tmdb=damage(fx.tmdb_tv_two_seasons(), rng))
                   | {"/tv/4242/season/1": (200, season)})


ENV_FILES = [
    "OMDB_API_KEY=abc\nTMDB_API_KEY=def\n", "# comment\r\n\r\nOMDB_API_KEY = abc \r\nexport TMDB_API_KEY=def\r\n",
    "OMDB_API_KEY='a b#c'\nTMDB_API_KEY=\"d # e\" # note\n", "OMDB_API_KEY=abc # note\nTMDB_API_KEY=a#b\n",
    "OMDB_API_KEY=\nOTHER=x\n", "OMDB_API_KEY=one\nOMDB_API_KEY=two\nTMDB_API_KEY=a=b\n", "",
]


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--output", type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument("--damaged", type=int, default=40, help="scenarios with damaged answers (default 40)")
    parser.add_argument("--seed", type=int, default=1)
    options = parser.parse_args()

    logging.disable(logging.CRITICAL)
    console, sys.stdout = sys.stdout, io.StringIO()
    try:
        golden = {"lookups": [run(*s) for s in [*scenarios(), *damaged_scenarios(options.damaged, options.seed)]]}
    finally:
        sys.stdout = console
    # TMDb sends up to three decimals: 0.000 to 10.000
    golden["rounding"] = " ".join(str(round(i / 1000, 1)) for i in range(10001))
    golden["envFiles"] = [
        {"text": t, **{k: (dotenv_values(stream=io.StringIO(t)).get(k) or "").strip() for k in ("OMDB_API_KEY", "TMDB_API_KEY")}}
        for t in ENV_FILES]
    options.output.parent.mkdir(parents=True, exist_ok=True)
    options.output.write_text(json.dumps(golden, indent=1, ensure_ascii=True) + "\n", encoding="ascii", newline="\n")
    print(len(golden["lookups"]), "lookups,", [x["name"] for x in golden["lookups"] if "error" in x], "stopped Python,", options.output.stat().st_size, "bytes")


if __name__ == "__main__":
    main()
