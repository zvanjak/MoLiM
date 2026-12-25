"""Read-only parser for the text files MoLiM writes next to each title.

Covers 'Film data - *.txt', 'Series data - *.txt' and 'Season N.txt' as
written by fileOperations.saveTXTWithMovieData / saveTXTWithSeriesData,
including files from the older cinemagoer versions:

  * numeric IMDb IDs without the 'tt' prefix
  * cp1252 text, from before MoLiM-3x5 switched to UTF-8
  * box office, countries and languages stored as Python literals
  * "UNAVAILABLE" and "Problem with ..." in place of missing people

Files are only ever opened for reading.
"""

from __future__ import annotations

import ast
import re
from dataclasses import dataclass, field
from pathlib import Path
from typing import Optional, Sequence

LEGACY_ENCODING = "cp1252"

FILM_PREFIX = "Film data - "
SERIES_PREFIX = "Series data - "

# Labels in the order they are written. The order matters: a plot can span
# several lines, and a line only counts as a new field if its label comes
# after the current one.
_TITLE_LABELS = (
    "MovieID:", "Title:", "Year:", "Released:", "Runtime:", "Rating:",
    "Top 250:", "Votes:", "Genres:", "Directors:", "Countries:",
    "Languages:", "Producers:", "Writers:", "Box office:", "Cast:",
    "Plot:", "Saved on:",
)
_SEASON_LABELS = ("SeasonID:", "Num episodes:")
_EPISODE_LABELS = (
    "Episode   :", "Rating    :", "Votes     :", "Air date  :",
    "Year      :", "Plot      :",
)

_SEASON_FILE_RE = re.compile(r"^Season (\d+)\.txt$", re.IGNORECASE)
_NAME_YEAR_RE = re.compile(r"^(?P<name>.*\S)\s*\((?P<year>\d+)\)\s*$")
_FOLDER_RATING_RE = re.compile(r"IMDB-(\d+(?:\.\d+)?)")
_FOLDER_YEAR_RE = re.compile(r"\((\d{4})(?:, (\d+) seasons)?\)")


class TextFileError(ValueError):
    """The file cannot be used as MoLiM data."""


@dataclass
class EpisodeRecord:
    episode_number: int
    title: Optional[str] = None
    air_date: Optional[str] = None
    air_date_text: Optional[str] = None
    year: Optional[int] = None
    rating: Optional[float] = None
    votes: Optional[int] = None
    plot: Optional[str] = None


@dataclass
class SeasonRecord:
    season_number: int
    num_episodes: Optional[int] = None
    episodes: list[EpisodeRecord] = field(default_factory=list)


@dataclass
class TitleRecord:
    """One movie or series as described by one text file."""

    kind: str  # 'movie' or 'series'
    name: str
    imdb_id: Optional[str] = None
    imdb_name: Optional[str] = None
    year: Optional[int] = None
    release_date: Optional[str] = None
    release_date_text: Optional[str] = None
    runtime_min: Optional[int] = None
    rating: Optional[float] = None
    votes: Optional[int] = None
    top250_rank: Optional[int] = None
    box_office_text: Optional[str] = None
    box_office: dict[str, tuple[int, str]] = field(default_factory=dict)
    countries: Optional[str] = None
    languages: Optional[str] = None
    plot: Optional[str] = None
    saved_on: Optional[str] = None
    genres: list[str] = field(default_factory=list)
    people: dict[str, list[str]] = field(default_factory=dict)
    num_seasons: Optional[int] = None
    seasons: list[SeasonRecord] = field(default_factory=list)


# --------------------------------------------------------------------------- #
# Field values
# --------------------------------------------------------------------------- #


def normalize_imdb_id(value: str) -> Optional[str]:
    """'133093', '0133093' and 'tt0133093' all give 'tt0133093'.

    MoLiM writes 0 when it found no ID; that and an empty value give None.
    """
    match = re.fullmatch(r"(?:tt)?(\d+)", value.strip(), re.IGNORECASE)
    if match is None:
        if value.strip().lower() in ("", "none"):
            return None
        raise TextFileError(f"unrecognized MovieID {value.strip()!r}")
    digits = match.group(1).lstrip("0")
    return "tt" + digits.zfill(7) if digits else None


def _text(value: str) -> Optional[str]:
    """Value or None, treating MoLiM's placeholders as missing."""
    value = value.strip()
    low = value.lower()
    if low in ("", "none", "n/a") or low.startswith(("unavailable", "problem with")):
        return None
    return value


def _number(value: str) -> Optional[float]:
    """Positive number or None. MoLiM writes 0 for unknown."""
    try:
        number = float(value.replace(",", "").strip())
    except ValueError:
        return None
    return number if 0 < number < float("inf") else None


def _integer(value: str) -> Optional[int]:
    number = _number(value)
    return int(number) if number is not None else None


def _rating(value: str) -> Optional[float]:
    number = _number(value)
    return number if number is not None and number <= 10 else None


def _literal(value: str, expected: type):
    """Parse the str(list) / str(dict) values cinemagoer versions wrote."""
    try:
        parsed = ast.literal_eval(value)
    except (ValueError, SyntaxError, MemoryError, RecursionError):
        return None
    return parsed if isinstance(parsed, expected) else None


def _names(value: str) -> list[str]:
    """Split a comma separated list, dropping blanks and repeats."""
    text = _text(value)
    if text is None:
        return []
    parts = _literal(text, list) if text.startswith("[") else None
    if parts is None:
        # Keep "Sammy Davis, Jr." together.
        parts = re.split(r",(?!\s*(?:Jr|Sr)\.?\s*(?:,|$))", text)
    names = (" ".join(str(part).split()) for part in parts)
    return list(dict.fromkeys(name for name in names if name))


_MONTHS = {
    name: number for number, name in enumerate(
        ("jan", "feb", "mar", "apr", "may", "jun",
         "jul", "aug", "sep", "oct", "nov", "dec"), start=1)
}


def _iso_date(value: Optional[str]) -> Optional[str]:
    """'2023-05-15', '15 May 2023' or '15 May. 2023 (USA)' to ISO."""
    if not value:
        return None
    match = re.match(r"(\d{4})-(\d{2})-(\d{2})\b", value)
    if match:
        return match.group(0)
    match = re.match(r"(\d{1,2}) ([A-Za-z]{3})[a-z]*\.? (\d{4})\b", value)
    if match and match.group(2).lower() in _MONTHS:
        month = _MONTHS[match.group(2).lower()]
        return f"{match.group(3)}-{month:02d}-{int(match.group(1)):02d}"
    return None


_CURRENCIES = {"$": "USD", "US$": "USD", "€": "EUR", "£": "GBP"}


def _money(value: str) -> Optional[tuple[int, str]]:
    """'$467,222,728, 18 Nov 2023' to (467222728, 'USD')."""
    match = re.match(r"\s*([^\d\s,.-]{1,4})\s*(\d{1,3}(?:,\d{3})+|\d+)", value)
    if match is None:
        return None
    symbol = match.group(1)
    return int(match.group(2).replace(",", "")), _CURRENCIES.get(symbol, symbol)


def _box_office(text: Optional[str]) -> dict[str, tuple[int, str]]:
    if text is None:
        return {}
    figures = _literal(text, dict) if text.startswith("{") else None
    if figures is None:
        # OMDb gives a single figure, the US and Canada gross.
        figures = {"gross domestic": text}

    amounts: dict[str, tuple[int, str]] = {}
    for label, value in figures.items():
        low = str(label).lower()
        if "budget" in low:
            kind = "budget"
        elif "opening" in low:
            kind = "opening_weekend"
        elif "gross" in low and "world" in low:
            kind = "gross_worldwide"
        elif "gross" in low:
            kind = "gross_domestic"
        else:
            continue
        money = _money(str(value))
        if money is not None:
            amounts.setdefault(kind, money)
    return amounts


# --------------------------------------------------------------------------- #
# Files
# --------------------------------------------------------------------------- #


def _read_lines(path: Path) -> list[str]:
    raw = path.read_bytes()
    try:
        text = raw.decode("utf-8-sig")
    except UnicodeDecodeError:
        try:
            text = raw.decode(LEGACY_ENCODING)
        except UnicodeDecodeError as exc:
            raise TextFileError(f"not UTF-8 or {LEGACY_ENCODING} text") from exc
    if "\0" in text:
        raise TextFileError("contains binary data")
    return text.replace("\r\n", "\n").split("\n")


def _read_fields(lines: Sequence[str], labels: Sequence[str]) -> dict[str, str]:
    fields: dict[str, str] = {}
    current = -1
    for line in lines:
        for index in range(current + 1, len(labels)):
            if line.startswith(labels[index]):
                current = index
                fields[labels[index]] = line[len(labels[index]):]
                break
        else:
            if current >= 0:
                fields[labels[current]] += "\n" + line
    return {label: value.strip() for label, value in fields.items()}


def read_title_file(path: Path) -> TitleRecord:
    """Parse one 'Film data' or 'Series data' file, with its season files."""
    kind = "series" if path.name.startswith(SERIES_PREFIX) else "movie"
    prefix = SERIES_PREFIX if kind == "series" else FILM_PREFIX

    lines = _read_lines(path)
    fields = _read_fields(lines[1:], _TITLE_LABELS)
    if "Title:" not in fields and "MovieID:" not in fields:
        raise TextFileError("no MovieID or Title line")

    def get(label: str) -> str:
        return fields.get(label, "")

    header = _NAME_YEAR_RE.match(lines[0]) or _NAME_YEAR_RE.match(path.stem[len(prefix):])
    folder = path.parent.name
    folder_year = _FOLDER_YEAR_RE.search(folder)
    folder_rating = _FOLDER_RATING_RE.search(folder)

    record = TitleRecord(
        kind=kind,
        name=header.group("name").strip() if header else path.stem[len(prefix):].strip(),
        imdb_id=normalize_imdb_id(get("MovieID:")),
        imdb_name=get("Title:") or None,
        # Same fallback to the folder name as loadIMDBMovieDataFromFilmData.
        year=_integer(get("Year:")) or (int(folder_year.group(1)) if folder_year else None),
        runtime_min=_integer(get("Runtime:").removesuffix("min")),
        rating=_rating(get("Rating:")) or (_rating(folder_rating.group(1)) if folder_rating else None),
        votes=_integer(get("Votes:")),
        countries=", ".join(_names(get("Countries:"))) or None,
        languages=", ".join(_names(get("Languages:"))) or None,
        plot=_text(get("Plot:")),
        saved_on=_iso_date(get("Saved on:")),
        genres=_names(get("Genres:")),
        people={
            "director": _names(get("Directors:")),
            "producer": _names(get("Producers:")),
            "writer": _names(get("Writers:")),
            "actor": _names(get("Cast:")),
        },
    )
    if kind == "movie":
        record.release_date_text = _text(get("Released:"))
        record.release_date = _iso_date(record.release_date_text)
        record.top250_rank = _integer(get("Top 250:"))
        record.box_office_text = _text(get("Box office:"))
        record.box_office = _box_office(record.box_office_text)
    else:
        record.seasons = _read_seasons(path.parent)
        if folder_year and folder_year.group(2):
            record.num_seasons = int(folder_year.group(2)) or None
        record.num_seasons = record.num_seasons or len(record.seasons) or None
    return record


def _read_seasons(folder: Path) -> list[SeasonRecord]:
    seasons = []
    for path in folder.iterdir():
        match = _SEASON_FILE_RE.match(path.name)
        if match is None:
            continue
        try:
            seasons.append(_read_season(path, int(match.group(1))))
        except (OSError, TextFileError) as exc:
            # Fail the whole series, so that a season is never dropped silently.
            raise TextFileError(f"{path.name}: {exc}") from exc
    return sorted(seasons, key=lambda season: season.season_number)


def _read_season(path: Path, season_number: int) -> SeasonRecord:
    lines = _read_lines(path)
    starts = [i for i, line in enumerate(lines) if line.startswith(_EPISODE_LABELS[0])]
    header = _read_fields(lines[:starts[0]] if starts else lines, _SEASON_LABELS)
    if "SeasonID:" not in header:
        raise TextFileError("no SeasonID line")

    season = SeasonRecord(season_number)
    for number, (start, end) in enumerate(zip(starts, starts[1:] + [len(lines)]), start=1):
        fields = _read_fields(lines[start:end], _EPISODE_LABELS)
        values = [fields.get(label, "") for label in _EPISODE_LABELS]
        title, rating, votes, air_date, year, plot = values
        season.episodes.append(EpisodeRecord(
            episode_number=number,
            title=title or None,
            air_date=_iso_date(air_date),
            air_date_text=_text(air_date),
            year=_integer(year),
            rating=_rating(rating),
            votes=_integer(votes),
            plot=_text(plot),
        ))
    season.num_episodes = _integer(header.get("Num episodes:", "")) or len(season.episodes) or None
    return season
