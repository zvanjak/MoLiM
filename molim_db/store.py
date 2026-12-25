"""LibraryStore: writes movies and series into a schema.sql database."""

from __future__ import annotations

import hashlib
import json
import sqlite3
from dataclasses import asdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Iterable, Optional

from molim_db.text_files import TitleRecord

SCHEMA_FILE = Path(__file__).with_name("schema.sql")
APPLICATION_ID = 1299139661  # must match schema.sql
SCHEMA_VERSION = 1

_MOVIE_COLUMNS = (
    "imdb_id", "name", "imdb_name", "year", "release_date",
    "release_date_text", "runtime_min", "rating", "votes", "top250_rank",
    "box_office_text", "countries", "languages", "plot", "saved_on",
)
_SERIES_COLUMNS = (
    "imdb_id", "name", "imdb_name", "year", "num_seasons", "runtime_min",
    "rating", "votes", "countries", "languages", "plot", "saved_on",
)


class StoreError(RuntimeError):
    """The database file cannot be used as a MoLiM library."""


class LibraryStore:
    """One open library database. Use as a context manager.

    Nothing is committed until commit(); leaving the block without it
    discards the changes.
    """

    def __init__(self, path: Path | str) -> None:
        try:
            self.connection = sqlite3.connect(path)
        except sqlite3.Error as exc:
            raise StoreError(f"{path}: {exc}") from exc
        self.connection.row_factory = sqlite3.Row
        try:
            self._prepare(path)
        except sqlite3.DatabaseError as exc:
            self.connection.close()
            raise StoreError(f"{path}: {exc}") from exc
        except StoreError:
            self.connection.close()
            raise

    def __enter__(self) -> "LibraryStore":
        return self

    def __exit__(self, *exc_info) -> None:
        self.connection.close()

    def commit(self) -> None:
        self.connection.commit()

    def _prepare(self, path: Path | str) -> None:
        db = self.connection
        db.execute("PRAGMA foreign_keys = ON")
        if db.execute("SELECT count(*) FROM sqlite_master").fetchone()[0] == 0:
            schema = SCHEMA_FILE.read_text(encoding="utf-8")
            db.executescript(f"BEGIN;\n{schema}\nCOMMIT;")
            return
        if db.execute("PRAGMA application_id").fetchone()[0] != APPLICATION_ID:
            raise StoreError(f"{path} is a database, but not a MoLiM library")
        version = db.execute("PRAGMA user_version").fetchone()[0]
        if version != SCHEMA_VERSION:
            raise StoreError(
                f"{path} has schema version {version}; this MoLiM supports {SCHEMA_VERSION}")

    # ----- titles --------------------------------------------------------- #

    def save_title(self, record: TitleRecord) -> tuple[int, str]:
        """Insert or update a title. Returns (id, outcome).

        Outcome is 'added', 'updated', 'unchanged', or 'kept' when the
        database already holds data saved on a later date.
        """
        table = "movies" if record.kind == "movie" else "series"
        columns = _MOVIE_COLUMNS if record.kind == "movie" else _SERIES_COLUMNS
        values = {column: getattr(record, column) for column in columns}
        values["import_hash"] = _hash(record)
        now = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        values["updated_at"] = now

        existing = self._find(table, record)
        if existing is None:
            values["created_at"] = now
            cursor = self.connection.execute(
                f"INSERT INTO {table} ({', '.join(values)})"
                f" VALUES ({', '.join('?' * len(values))})",
                list(values.values()))
            title_id, outcome = cursor.lastrowid, "added"
        else:
            title_id = existing["id"]
            if existing["import_hash"] == values["import_hash"]:
                return title_id, "unchanged"
            if existing["imdb_id"] and not record.imdb_id:
                return title_id, "kept"
            if (record.saved_on or "") < (existing["saved_on"] or ""):
                if record.imdb_id and not existing["imdb_id"]:
                    self.connection.execute(
                        f"UPDATE {table} SET imdb_id = ? WHERE id = ?",
                        (record.imdb_id, title_id))
                return title_id, "kept"
            self.connection.execute(
                f"UPDATE {table} SET {', '.join(f'{c} = ?' for c in values)} WHERE id = ?",
                [*values.values(), title_id])
            outcome = "updated"

        self._save_details(record, title_id)
        return title_id, outcome

    def _find(self, table: str, record: TitleRecord) -> Optional[sqlite3.Row]:
        """Match on IMDb ID; without one on either side, on name and year."""
        db = self.connection
        if record.imdb_id:
            row = db.execute(
                f"SELECT * FROM {table} WHERE imdb_id = ?", (record.imdb_id,)).fetchone()
            if row is not None:
                return row
        only_without_id = "AND imdb_id IS NULL" if record.imdb_id else ""
        rows = db.execute(
            f"SELECT * FROM {table} WHERE name = ? AND year IS ? {only_without_id}"
            " ORDER BY imdb_id IS NOT NULL",
            (record.name, record.year)).fetchall()
        # Two titles with different IDs can share a name and year. Then a
        # record without an ID belongs to neither for certain.
        if rows and (len(rows) == 1 or rows[0]["imdb_id"] is None):
            return rows[0]
        return None

    def _save_details(self, record: TitleRecord, title_id: int) -> None:
        db = self.connection
        kind, key = record.kind, f"{record.kind}_id"

        db.execute(f"DELETE FROM {kind}_genres WHERE {key} = ?", (title_id,))
        db.executemany(
            f"INSERT INTO {kind}_genres ({key}, genre_id, position) VALUES (?, ?, ?)",
            [(title_id, self._name_id("genres", name), position)
             for position, name in enumerate(record.genres, start=1)])

        db.execute(f"DELETE FROM {kind}_people WHERE {key} = ?", (title_id,))
        db.executemany(
            f"INSERT INTO {kind}_people ({key}, person_id, role, position) VALUES (?, ?, ?, ?)",
            [(title_id, self._name_id("people", name), role, position)
             for role, names in record.people.items()
             for position, name in enumerate(names, start=1)])

        if kind == "movie":
            db.execute("DELETE FROM movie_box_office WHERE movie_id = ?", (title_id,))
            db.executemany(
                "INSERT INTO movie_box_office (movie_id, kind, amount, currency)"
                " VALUES (?, ?, ?, ?)",
                [(title_id, figure, amount, currency)
                 for figure, (amount, currency) in record.box_office.items()])
            return

        db.execute("DELETE FROM seasons WHERE series_id = ?", (title_id,))
        for season in record.seasons:
            season_id = db.execute(
                "INSERT INTO seasons (series_id, season_number, num_episodes) VALUES (?, ?, ?)",
                (title_id, season.season_number, season.num_episodes)).lastrowid
            db.executemany(
                "INSERT INTO episodes (season_id, episode_number, title, air_date,"
                " air_date_text, year, rating, votes, plot)"
                " VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)",
                [(season_id, e.episode_number, e.title, e.air_date, e.air_date_text,
                  e.year, e.rating, e.votes, e.plot) for e in season.episodes])

    def _name_id(self, table: str, name: str) -> int:
        self.connection.execute(
            f"INSERT INTO {table} (name) VALUES (?) ON CONFLICT (name) DO NOTHING", (name,))
        return self.connection.execute(
            f"SELECT id FROM {table} WHERE name = ?", (name,)).fetchone()[0]

    # ----- locations ------------------------------------------------------ #

    def locations(self, kind: str) -> dict[str, int]:
        """Data file path -> title id, for 'movie' or 'series'."""
        return {row[0]: row[1] for row in self.connection.execute(
            f"SELECT data_file, {kind}_id FROM {kind}_files")}

    def save_location(self, kind: str, title_id: int, data_file: str, folder_path: str) -> None:
        self.connection.execute(
            f"INSERT INTO {kind}_files (data_file, folder_path, {kind}_id) VALUES (?, ?, ?)"
            f" ON CONFLICT (data_file) DO UPDATE SET"
            f" folder_path = excluded.folder_path, {kind}_id = excluded.{kind}_id",
            (data_file, folder_path, title_id))

    def remove_locations(self, kind: str, data_files: Iterable[str]) -> None:
        self.connection.executemany(
            f"DELETE FROM {kind}_files WHERE data_file = ?", [(path,) for path in data_files])

    def remove_unused_names(self) -> None:
        """Drop people and genres that no title refers to any more."""
        for table, key in (("people", "person_id"), ("genres", "genre_id")):
            self.connection.execute(
                f"DELETE FROM {table} WHERE id NOT IN (SELECT {key} FROM movie_{table}"
                f" UNION SELECT {key} FROM series_{table})")


def _hash(record: TitleRecord) -> str:
    data = json.dumps(asdict(record), sort_keys=True, ensure_ascii=True)
    return hashlib.sha256(data.encode("ascii")).hexdigest()
