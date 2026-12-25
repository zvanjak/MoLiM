"""Open a library database made by the C# version with the Python version, and import the same library again.

    .venv\\Scripts\\python dotnet\\golden\\check_database.py molim.db library

The tests run this on a temporary copy. Prints "ok" when Python finds nothing to change.
"""
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))

from molim_db import LibraryStore, import_library  # noqa: E402

database, library = sys.argv[1:]
if not Path(database).is_file():
    raise SystemExit("no such database")
with LibraryStore(database) as store:
    def tables():
        return [line for line in store.connection.iterdump()]

    before = tables()
    schema = [row[0] for row in store.connection.execute("SELECT sql FROM sqlite_master WHERE sql IS NOT NULL ORDER BY name")]
    with LibraryStore(":memory:") as fresh:
        expected = [row[0] for row in fresh.connection.execute("SELECT sql FROM sqlite_master WHERE sql IS NOT NULL ORDER BY name")]
    if schema != expected:
        raise SystemExit("the tables differ from schema.sql")
    if store.connection.execute("PRAGMA foreign_key_check").fetchall() or store.connection.execute("PRAGMA integrity_check").fetchone()[0] != "ok":
        raise SystemExit("the database is damaged")
    report = import_library(store, [library])
    outcomes = {**report.titles["movie"]}.keys() | {**report.titles["series"]}.keys()
    if outcomes != {"unchanged"} or report.removed_locations or tables() != before:
        raise SystemExit(f"Python changes it: {report}")
print("ok")
