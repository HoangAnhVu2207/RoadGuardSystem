#!/usr/bin/env python3
"""Build the additive RC4 SQL upgrade from the pinned release commit."""

import re
import subprocess
import sys


GUARDED = (
    "RC4-BE-B1.schema.sql",
    "RC4-BE-B2.routes.sql",
    "RC4-BE-B2.schema.sql",
    "RC4-BE-B3.schema.sql",
    "RC4-BE-B3.captures.sql",
)
GUARDED_AFTER_B4 = "RC4-BE-B5.schema.sql"
TABLES = re.compile(r"^\s*CREATE TABLE dbo\.(\w+)\s*\(", re.I | re.M)


def read(revision, repository, name):
    result = subprocess.check_output(
        ["git", f"--git-dir={repository}", "show", f"{revision}:planning/development/{name}"]
    ).decode("utf-8-sig")
    if re.search(r"^\s*GO(?:\s|$)", result, re.M | re.I):
        raise ValueError(f"Unexpected batch separator in {name}")
    return result


def guard(script, name):
    tables = TABLES.findall(script)
    if not tables:
        raise ValueError(f"No tables found in {name}")
    counts = " + ".join(f"(CASE WHEN OBJECT_ID(N'dbo.{table}', N'U') IS NULL THEN 0 ELSE 1 END)" for table in tables)
    return (
        f"DECLARE @existing int = {counts};\n"
        f"IF @existing NOT IN (0, {len(tables)})\n"
        f"    THROW 51000, 'Incomplete schema group: {name}', 1;\n"
        f"IF @existing = 0 BEGIN\n{script}\nEND;\n"
    )


def build(revision, repository):
    scripts = ["""SET XACT_ABORT ON;
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_WARNINGS ON;
SET ANSI_PADDING ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
BEGIN TRANSACTION;"""]
    catalog = read(revision, repository, "RC4-BE-B0.catalog.sql")
    scripts.append(f"IF NOT EXISTS (SELECT 1 FROM dbo.DefectTypes) BEGIN\n{catalog}\nEND;")
    names = (*GUARDED, "RC4-BE-B4.schema.sql", GUARDED_AFTER_B4, "RC4-BE-B6.schema.sql",
             "RC4-WEB-PM-06.schema.sql", "RC4-ROUTE-SETUP.schema.sql", "RC4-PM11.schema.sql",
             "RC4-PM13-AI.sql", "RC4-PM13-Codes.sql")
    for name in names:
        script = read(revision, repository, name)
        scripts.append(guard(script, name) if name in (*GUARDED, GUARDED_AFTER_B4) else script)
    scripts.append("""IF @@TRANCOUNT <> 1
    THROW 51000, 'Unexpected RC4 schema transaction depth.', 1;
COMMIT TRANSACTION;
PRINT 'RC4 additive schema ready';""")
    return "\nGO\n".join(scripts) + "\nGO\n"


if __name__ == "__main__":
    if len(sys.argv) != 3 or not re.fullmatch(r"[0-9a-f]{40}", sys.argv[1]):
        sys.exit("Usage: rc4-schema.py SOURCE_SHA GIT_DIRECTORY")
    sys.stdout.write(build(sys.argv[1], sys.argv[2]))
