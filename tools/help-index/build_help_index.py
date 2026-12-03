"""Builds the syntax help indexes: keyword or function -> official documentation page, per dialect.

Sources are the vendors' own published indexes, so every link is to official documentation:
  SQL Server   the Microsoft Learn table of contents in MicrosoftDocs/sql-docs (docs/toc.yml)
  PostgreSQL   the SQL commands list and the book index on postgresql.org
  SQLite       the language index and function pages on sqlite.org
  MySQL        the server's own help tables (mysql.help_topic), exported from a MySQL container,
               because dev.mysql.com refuses scripted downloads

Usage (from the repository root):
  wsl docker run -d --rm --name help-mysql -e MYSQL_ROOT_PASSWORD=throwaway mysql:8.4
  wsl docker exec help-mysql mysql -uroot -pthrowaway -N -B \
      -e "SELECT name, url FROM mysql.help_topic" > tmp/mysql-help-topics.tsv
  wsl docker rm -f help-mysql
  python tools/help-index/build_help_index.py --mysql-topics tmp/mysql-help-topics.tsv

Writes src/DataUi.Core/Help/<dialect>.json: {"base": url template, "topics": {KEY: path}}.
Keys are normalised (upper case; '_' and '-' as spaces) the same way as SyntaxHelp.Normalise.
"""

import argparse
import html
import json
import re
import urllib.request
from pathlib import Path

OUTPUT = Path(__file__).resolve().parents[2] / "src" / "DataUi.Core" / "Help"
USER_AGENT = "DataUi help index builder"


# Words the vendor indexes do not list under their own name, mapped by hand to the page that documents them.
SQL_SERVER_ALIASES = {
    "BEGIN TRY": "t-sql/language-elements/try-catch-transact-sql",
    "BEGIN CATCH": "t-sql/language-elements/try-catch-transact-sql",
    "GO": "t-sql/language-elements/sql-server-utilities-statements-go",
    "NVARCHAR": "t-sql/data-types/nchar-and-nvarchar-transact-sql",
    "VARBINARY": "t-sql/data-types/binary-and-varbinary-transact-sql",
    "NUMERIC": "t-sql/data-types/decimal-and-numeric-transact-sql",
}
POSTGRESQL_ALIASES = {
    "RAISE": "plpgsql-errors-and-messages.html",
    "ILIKE": "functions-matching.html#FUNCTIONS-LIKE",
    "LIKE": "functions-matching.html#FUNCTIONS-LIKE",
    "SIMILAR TO": "functions-matching.html#FUNCTIONS-SIMILARTO-REGEXP",
    "RETURNING": "dml-returning.html",
}
SQLITE_ALIASES = {
    "PRAGMA": "pragma.html",
}


def add_aliases(topics, aliases):
    for key, path in aliases.items():
        topics.setdefault(key, path)


def fetch(url):
    request = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
    with urllib.request.urlopen(request, timeout=60) as response:
        return response.read().decode("utf-8")


def normalise(text):
    text = html.unescape(text).upper().replace("()", "")
    text = re.sub(r"[_\-]", " ", text).lstrip("@")
    return re.sub(r"\s+", " ", text).strip()


def is_key(key):
    return bool(re.fullmatch(r"[A-Z][A-Z0-9 ]*", key)) and len(key) <= 60


def write(name, base, topics):
    OUTPUT.mkdir(parents=True, exist_ok=True)
    ordered = dict(sorted(topics.items()))
    path = OUTPUT / f"{name}.json"
    path.write_text(json.dumps({"base": base, "topics": ordered}, indent=0, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"{path.name}: {len(ordered)} topics")


def sql_server():
    toc = fetch("https://raw.githubusercontent.com/MicrosoftDocs/sql-docs/live/docs/toc.yml").splitlines()
    by_slug, by_name = {}, {}
    for index, line in enumerate(toc):
        match = re.match(r"\s*href:\s*(t-sql/\S+)\.md\s*$", line)
        if not match or re.search(r"tutorial|lesson|videos", match.group(1)):
            continue
        path = match.group(1)
        slug = path.rsplit("/", 1)[-1]
        if slug.endswith("-transact-sql"):
            key = normalise(slug[: -len("-transact-sql")])
            if is_key(key):
                by_slug.setdefault(key, path)
            # One page covers several types: int-bigint-smallint-and-tinyint, char-and-varchar.
            if path.startswith("t-sql/data-types/"):
                for word in key.split(" "):
                    if word != "AND":
                        by_slug.setdefault(word, path)
        for previous in toc[max(index - 3, 0):index][::-1]:
            name = re.match(r"\s*-?\s*name:\s*(.+?)\s*$", previous)
            if name:
                raw = name.group(1).strip("'\"")
                key = normalise(re.sub(r"\s*\(.*\)$", "", raw))
                # Statement names in the TOC are nested ("CREATE" > "SEQUENCE"); only names written
                # in upper case are keywords, and a name shared by several pages is too ambiguous.
                if raw == raw.upper() and is_key(key):
                    by_name.setdefault(key, set()).add(path)
                break
    topics = dict(by_slug)
    for key, paths in by_name.items():
        if key not in topics and len(paths) == 1:
            topics[key] = next(iter(paths))
    add_aliases(topics, SQL_SERVER_ALIASES)
    write("sqlserver", "https://learn.microsoft.com/sql/", topics)


def postgresql():
    topics = {}
    commands = fetch("https://www.postgresql.org/docs/current/sql-commands.html")
    for path, title in re.findall(r'href="(sql-[a-z0-9]+\.html)">([^<]+)</a>', commands):
        key = normalise(title)
        if is_key(key):
            topics.setdefault(key, path)
    book_index = fetch("https://www.postgresql.org/docs/current/bookindex.html")
    for entry in re.findall(r"<dt[^>]*>(.*?)</dt>", book_index, re.S):
        name = re.match(r"\s*([^,<]+),", entry)
        if not name:
            continue
        key = normalise(name.group(1))
        hrefs = re.findall(r'href="((?:functions|datatype|plpgsql|sql)-[^"]+)"', entry)
        if not hrefs or not is_key(key) or key in topics:
            continue
        topics[key] = next((href for href in hrefs if "#" in href), hrefs[0])
    add_aliases(topics, POSTGRESQL_ALIASES)
    write("postgresql", "https://www.postgresql.org/docs/{version}/", topics)


def sqlite():
    topics = {}
    language = fetch("https://sqlite.org/lang.html")
    for path, title in re.findall(r"<a href='(lang_[a-z_]+\.html)'>([^<]+)</a>", language):
        key = normalise(title)
        if is_key(key):
            topics.setdefault(key, path)
    pattern = re.compile(r'<a name="(\w+)"></a>|<b>(\w+)\(|The (\w+)\(\) function')
    for page in ["lang_corefunc.html", "lang_aggfunc.html", "lang_mathfunc.html", "lang_datefunc.html", "json1.html", "windowfunctions.html"]:
        anchor = None
        for match in pattern.finditer(fetch(f"https://sqlite.org/{page}")):
            if match.group(1):
                anchor = match.group(1)
                continue
            key = normalise(match.group(2) or match.group(3))
            if is_key(key) and key not in topics:
                topics[key] = f"{page}#{anchor}" if anchor else page
    add_aliases(topics, SQLITE_ALIASES)
    write("sqlite", "https://sqlite.org/", topics)


def mysql(topics_file):
    topics = {}
    prefix = re.compile(r"https://dev\.mysql\.com/doc/refman/[0-9.]+/en/")
    for line in Path(topics_file).read_text(encoding="utf-8").splitlines():
        name, _, url = line.partition("\t")
        key = normalise(name)
        if not url.startswith("https://dev.mysql.com/doc/refman/") or not is_key(key):
            continue
        path = prefix.sub("", url)
        # Function pages anchor each function as function_<name>.
        if path.endswith("functions.html") and re.fullmatch(r"[A-Z0-9_]+", name):
            path += "#function_" + name.lower().replace("_", "-")
        topics.setdefault(key, path)
    write("mysql", "https://dev.mysql.com/doc/refman/{version}/en/", topics)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--mysql-topics", required=True, help="TSV of mysql.help_topic name and url")
    arguments = parser.parse_args()
    sql_server()
    postgresql()
    sqlite()
    mysql(arguments.mysql_topics)
