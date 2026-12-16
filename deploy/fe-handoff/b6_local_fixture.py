"""B6 fixture and media inputs for the isolated roadguard-b6-local stack."""
import json
import math
import os
import re
import subprocess
from decimal import Decimal, ROUND_HALF_UP
from pathlib import Path
from uuid import NAMESPACE_URL, uuid5

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
MEDIA = Path(os.environ.get("RG_B6_MEDIA", "D:/RoadGuard-Bo-Test/Bản chính")).resolve()
STACK = "roadguard-b6-local"
IMAGE = "roadguard-b6-api:local"
VERSION = "b6-local-g1"
PROJECT = str(uuid5(NAMESPACE_URL, "roadguard-local-b6-project"))
DEVICE = str(uuid5(NAMESPACE_URL, "roadguard-local-b6-drone"))
PM = "72f84201-a001-4000-8000-000000000103"
OPERATOR = "72f84201-a001-4000-8000-000000000105"
SHORT = "01-Kenh-Dong-ven-kenh"
CANAL = "02-Kenh-Dong-doan-cong"
DS2 = "03-Duong-so-2"
LEGS = [(0, 10, "A"), (10, 15, "A"), (15, 19, "A"), (19, 22, "A")]


def docker(*args, input=None):
    return subprocess.run(["docker", *args], input=input, text=True, encoding="utf-8",
                          capture_output=True, check=True, timeout=180).stdout


def container(service):
    name = f"{STACK}-{service}-1"
    label = docker("inspect", "--format", '{{index .Config.Labels "com.docker.compose.project"}}', name)
    if label.strip() != STACK:
        raise RuntimeError("B6 fixture requires its own Compose project")
    return name


def sql(script):
    # The persisted handoff marker must agree with the generated database name.
    command = """set -eu
export SQLCMDPASSWORD="$(cat /handoff/sql-password)"
tool=/opt/mssql-tools/bin/sqlcmd
db="$("$tool" -S localhost -U sa -b -h -1 -W -Q "SET NOCOUNT ON; SELECT name FROM sys.databases WHERE name LIKE 'RoadGuard[_]FE[_]%';" | tr -d '\r')"
[[ "$db" =~ ^RoadGuard_FE_[a-f0-9]{32}$ ]]
exec "$tool" -S localhost -U sa -b -r 0 -y 0 -d "$db" -i /dev/stdin
"""
    guard = """
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_WARNINGS ON;
SET ANSI_PADDING ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
IF NOT EXISTS (
    SELECT 1 FROM sys.extended_properties WHERE class=0 AND name=N'RoadGuardSandboxOwner'
      AND N'RoadGuard_FE_'+CONVERT(nvarchar(32),value)=DB_NAME()
) THROW 51000, 'B6 fixture requires the owned handoff database.', 1;
"""
    try:
        return docker("exec", "-i", container("sql"), "bash", "-ec", command, input=guard + script)
    except subprocess.CalledProcessError as error:
        raise RuntimeError(error.stdout.strip() or error.stderr.strip() or "B6 fixture SQL command failed") from None


def stable(name):
    return str(uuid5(NAMESPACE_URL, "roadguard-b6-local:" + name))


def media_path(directory, file_name):
    paths = list((MEDIA / directory).rglob(file_name))
    if len(paths) != 1:
        raise RuntimeError(f"Expected exactly one {file_name}, found {len(paths)}")
    return paths[0]


def centerline(directory, code):
    return json.loads((MEDIA / directory / "GeoJSON-100m" / f"{code}.geojson")
                      .read_text(encoding="utf-8-sig"))["geometry"]["coordinates"]


def meters(lon_lat, origin):
    scale = 111_195
    return ((lon_lat[0] - origin[0]) * scale * math.cos(math.radians(origin[1])),
            (lon_lat[1] - origin[1]) * scale)


def measured_route(line, length):
    points = [tuple(map(lambda n: round(n, 7), pt)) for pt in line]
    local = [meters(pt, points[0]) for pt in points]
    offsets = [0.0]
    for left, right in zip(local, local[1:]):
        offsets.append(offsets[-1] + math.dist(left, right))
    return [(round(length * offset / offsets[-1], 3), point) for offset, point in zip(offsets, points)]


def routes():
    first, second, *_ = centerline(SHORT, "KD-V-01")
    step = (second[0] - first[0], second[1] - first[1])
    factor = math.hypot(*meters(second, first))
    short = [(m, tuple(round(first[i] + m * step[i] / factor, 7) for i in range(2))) for m in range(23)]
    parts = [(0, 3, 5), (3, 7, 7), (7, 12, 6), (12, 22, 8)]
    return {
        "short": (short, parts, False, (2, 2, 2, 0)),
        "two-strips": (short, parts, True, (2, 2, 2, 0)),
        "canal": (measured_route(centerline(CANAL, "KD-C-01"), 100), [(0, 100, 6)], False, (30, 35, 35, 0)),
        "ds2": (measured_route(centerline(DS2, "DS2-04"), 100), [(0, 100, 6)], False, (30, 35, 35, 0)),
    }


def seed():
    b2 = (ROOT / "planning/development/RC4-BE-B2.routes.sql").read_text(encoding="utf-8-sig")
    b6 = (ROOT / "planning/development/RC4-BE-B6.schema.sql").read_text(encoding="utf-8-sig")
    statements = [f"""
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.CrewTaskRoutes', N'U') IS NULL BEGIN
{b2}
END;
{b6}
IF NOT EXISTS (SELECT 1 FROM dbo.Projects WHERE Id='{PROJECT}')
BEGIN
INSERT dbo.Projects(Id,ProjectCode,Name,EngineeringUtmSrid,Status,CreatedAt)
VALUES('{PROJECT}','B6-LOCAL','B6 Drone Local Fixture',32648,2,SYSUTCDATETIME());
INSERT dbo.ProjectMembers(Id,ProjectId,UserId,RoleCode,ValidFrom,Status,IsPrimary)
VALUES(NEWID(),'{PROJECT}','{PM}','PM','2020-01-01',1,1),
      (NEWID(),'{PROJECT}','{OPERATOR}','DRONE_OPERATOR','2020-01-01',1,0);
INSERT dbo.DroneDevices(Id,SerialNo,Status,Model) VALUES('{DEVICE}','B6-LOCAL-DRONE',1,'B6 demo');
"""]
    warranty = "2035-12-31T23:59:59+00:00"
    for name, (points, sections, extra_strip, profile) in routes().items():
        route = stable(name)
        line = json.dumps([point for _, point in points], separators=(",", ":"))
        rows = ",".join(f"('{PROJECT}','{route}','{VERSION}',{m},{x:.7f},{y:.7f})" for m, (x, y) in points)
        statements.append(f"""
INSERT dbo.CrewTaskRoutes(ProjectId,Id,GeometryVersion,Centerline,WarrantyEndsAt)
VALUES('{PROJECT}','{route}','{VERSION}','{line}','{warranty}');
INSERT dbo.DroneRouteMeasurePoints(ProjectId,RouteId,GeometryVersion,MeasureM,Longitude,Latitude) VALUES {rows};
INSERT dbo.DroneRouteProjectionProfiles(ProjectId,RouteId,GeometryVersion,MaxCrossTrackM,MaxSampleDistanceM,MaxMeasureStepM,BranchAmbiguityM)
VALUES('{PROJECT}','{route}','{VERSION}',{','.join(map(str, profile))});
""")
        for ordinal, (start, end, width) in enumerate(sections):
            section, version, segment_set, segment = (stable(f"{name}:{ordinal}:{key}") for key in ("s", "v", "ss", "seg"))
            # Version geometry is a metric LineString for the fixture. B6 projection reads the measured WGS84 route above.
            geometry = f"geometry::STGeomFromText('LINESTRING (663000 1210000, {663000 + end - start} 1210000)',32648)"
            strips = ("A", "B") if extra_strip and ordinal == 1 else ("A",)
            statements.append(f"""
INSERT dbo.RoadSections(Id,ProjectId,Code) VALUES('{section}','{PROJECT}','B6-{name}-{ordinal}');
INSERT dbo.RoadSectionVersions(Id,RoadSectionId,VersionNo,IsCurrent,Geometry,EffectiveFrom,ChangeReason)
VALUES('{version}','{section}',1,1,{geometry},SYSUTCDATETIME(),N'B6 local fixture');
INSERT dbo.RoadSegmentSets(Id,RoadSectionVersionId,Status,PublishedBy,PublishedAt)
VALUES('{segment_set}','{version}','PUBLISHED','{PM}',SYSUTCDATETIME());
INSERT dbo.RoadSegments(Id,SegmentSetId,RoadSectionVersionId,Sequence,FromOffsetMeters,ToOffsetMeters)
VALUES('{segment}','{segment_set}','{version}',1,0,{end-start});
INSERT dbo.CrewTaskRouteSections(ProjectId,RouteId,Ordinal,RoadSectionId,RoadSectionVersionId,FromM,ToM,WidthM,WarrantyEndsAt)
VALUES('{PROJECT}','{route}',{ordinal},'{section}','{version}',{start},{end},{width},'{warranty}');
""")
            for strip in strips:
                statements.append(f"""
INSERT dbo.DroneRouteStrips(ProjectId,RouteId,GeometryVersion,SectionId,StripId,FromM,ToM)
VALUES('{PROJECT}','{route}','{VERSION}','{section}','{strip}',{start},{end});
""")
    sql("".join(statements) + "\nEND; COMMIT;")


def tool(binary, path, *args):
    source = path.relative_to(MEDIA).as_posix()
    return docker("run", "--rm", "--network", "none", "--mount", f"type=bind,source={MEDIA},target=/media,readonly",
                  "--entrypoint", binary, IMAGE, *(str(a).replace("{input}", "/media/" + source) for a in args))


def milliseconds(seconds):
    return int((Decimal(seconds) * 1000).quantize(Decimal("1"), rounding=ROUND_HALF_UP))


def timeline(path):
    metadata = json.loads(tool("ffprobe", path, "-v", "error", "-select_streams", "v:0",
                               "-show_entries", "stream=start_time,duration:format=start_time", "-of", "json", "{input}"))
    track = metadata["streams"][0]
    start = Decimal(track["start_time"]) - Decimal(metadata["format"]["start_time"])
    return milliseconds(start), milliseconds(start + Decimal(track["duration"]))


def timestamp(ms):
    seconds, millis = divmod(ms, 1000)
    minutes, seconds = divmod(seconds, 60)
    hours, minutes = divmod(minutes, 60)
    return f"{hours:02}:{minutes:02}:{seconds:02},{millis:03}"


def write_sidecar(path, target, bounds, samples, gap=False):
    start, end = bounds
    cues = []
    for i, (lon, lat) in enumerate(samples):
        left = start + (end - start) * i // len(samples) + (1 if gap and i == 1 else 0)
        right = start + (end - start) * (i + 1) // len(samples)
        cues.append(f"{i+1}\n{timestamp(left)} --> {timestamp(right)}\nGPS ({lon:.7f}, {lat:.7f}, 16)\n")
    target.mkdir(parents=True, exist_ok=True)
    result = target / f"{path.stem}-{'gap' if gap else len(samples)}.srt"
    result.write_text("\n".join(cues), encoding="utf-8")
    return result


def embedded_oracle(path, route):
    points, _, _, (cross_track, max_sample, max_step, _) = routes()[route]
    start, end = timeline(path)
    srt = tool("ffmpeg", path, "-nostdin", "-v", "error", "-i", "{input}", "-map", "0:s:0", "-f", "srt", "pipe:1")
    clock = r"(\d\d):(\d\d):(\d\d),(\d{3})"
    def as_ms(parts):
        h, m, s, ms = map(int, parts)
        return ((h * 60 + m) * 60 + s) * 1000 + ms
    cues = []
    for block in srt.strip().split("\n\n"):
        slots = re.search(clock + " --> " + clock, block)
        gps = re.search(r"GPS\s*\(\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)", block, re.I)
        if not gps:
            lat = re.search(r"\blatitude:\s*(-?[\d.]+)", block, re.I)
            lon = re.search(r"\blongitude:\s*(-?[\d.]+)", block, re.I)
            fix = (float(lon[1]), float(lat[1])) if lat and lon else None
        else:
            fix = tuple(map(float, gps.groups()))
        if slots and fix:
            cues.append((as_ms(slots.groups()[:4]), as_ms(slots.groups()[4:]), fix))
    if not cues:
        return {"state": "SUPPLEMENT_REQUIRED", "cues": 0}
    cursor = start
    for left, right, _ in cues:
        if left > cursor:
            return {"state": "GPS_GAP", "cues": len(cues), "gap": [cursor, left]}
        cursor = max(cursor, right)
    if cursor < end:
        return {"state": "GPS_GAP", "cues": len(cues), "gap": [cursor, end]}
    origin = points[0][1]
    vertices = [(m, meters(pt, origin)) for m, pt in points]
    def snap(point):
        def segment(left, right):
            a, (x, y) = left
            b, (u, v) = right
            dx, dy = u - x, v - y
            weight = min(1, max(0, ((point[0]-x)*dx + (point[1]-y)*dy) / (dx*dx+dy*dy)))
            return math.dist(point, (x+dx*weight, y+dy*weight)), a + weight*(b-a)
        distance, measure = min(segment(a, b) for a, b in zip(vertices, vertices[1:]))
        return measure if distance <= cross_track else None
    local = [(meters(pt, origin), snap(meters(pt, origin))) for left, _, pt in cues if start <= left < end]
    candidates = [sorted((a, b)) for (p, a), (q, b) in zip(local, local[1:])
                  if a is not None and b is not None and 0 < abs(a-b) <= max_step and math.dist(p, q) <= max_sample]
    intervals = union(candidates)
    return {"state": "PASSED" if intervals else "SUPPLEMENT_REQUIRED", "cues": len(cues),
            "intervalsM": intervals, "coveredM": sum(b-a for a, b in intervals)}


def union(candidates):
    intervals = []
    for a, b in sorted(candidates):
        if intervals and a <= intervals[-1][1]:
            intervals[-1][1] = max(b, intervals[-1][1])
        else:
            intervals.append([a, b])
    return intervals


if __name__ == "__main__":
    seed()
    print("Local B6 route fixtures are ready.")
