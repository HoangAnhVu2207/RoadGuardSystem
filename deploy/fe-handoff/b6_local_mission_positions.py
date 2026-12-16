"""Local B6 W32Ã¢â‚¬â€œM19 acceptance using unmodified MP4s and embedded GPS.

Run with Python 3.11+, FFmpeg on PATH, and PROJ via pyproj:
  uv run --no-project --with pyproj==3.7.2 python deploy/fe-handoff/b6_local_mission_positions.py --output PATH
Start the owned local stack from the repository root:
  docker compose -p roadguard-b6-positions-local -f deploy/fe-handoff/compose.yaml -f deploy/fe-handoff/compose.b6-local.yaml -f deploy/fe-handoff/b6_mission_positions.compose.yaml up --build --wait -d api
Use --preflight for offline media and geometry checks or --mapping legacy to
exercise exact legacy B2 mappings.
"""
import argparse
import json
import math
import re
import subprocess
from itertools import pairwise
from pathlib import Path
from uuid import UUID, uuid4

from pyproj import Transformer

import b6_local_fixture as fixture
from b6_local_acceptance import BoundApi, Mission, OP, PM, db_clip, file_hash, login, require, save, send, upload, valid_etag


STACK = "roadguard-b6-positions-local"
GEOMETRY_VERSION = "mission-positions-legacy-fixture"
PLAN_MODE = "MISSION_POSITIONS"
SRID = 32648
PROJECT_WARRANTY = "2035-12-31"
TO_METERS = Transformer.from_crs(4326, SRID, always_xy=True)
TO_WGS84 = Transformer.from_crs(SRID, 4326, always_xy=True)
MEDIA_SOURCE = (
    ("LEFT_LANE", "KD-C-01-DJI_0164.mp4"),
    ("RIGHT_LANE", "KD-C-01-DJI_0165.mp4"),
    ("CENTER", "KD-C-02-DJI_0164.mp4"),
)


def asset(name):
    return fixture.media_path(fixture.CANAL, name)


def section_length(points):
    return round(sum(math.dist(a, b) for a, b in pairwise(points)), 3)


def canal_sections():
    lines = [fixture.centerline(fixture.CANAL, f"KD-C-0{n}") for n in (1, 2)]
    points = [list(TO_METERS.itransform(line)) for line in lines]
    require(points[0][-1] == points[1][0], "GeoJSON centerlines do not share an endpoint")
    return [(points[0], 3, False), (points[1], 5, True)]


def route_9km():
    return [([(500000 + start, 1200000), (500000 + end, 1200000)], width, reverse)
            for start, end, width, reverse in ((0, 2600, 3, False), (2600, 3400, 4, True), (3400, 9000, 5, False))]


def ranges(sections):
    start = 0
    for points, width, _ in sections:
        end = round(start + section_length(points), 3)
        yield start, end, width
        start = end


def embedded_oracle(path, sections, clip_range):
    command = ["ffmpeg", "-nostdin", "-v", "error", "-i", str(path), "-map", "0:s:0", "-f", "srt", "pipe:1"]
    srt = subprocess.run(command, check=True, capture_output=True, text=True, encoding="utf-8", timeout=30).stdout
    fix = r"GPS\s*\(\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)"
    samples = list(TO_METERS.itransform(tuple(map(float, match)) for match in re.findall(fix, srt)))
    require(len(samples) > 1, f"{path.name} lacks usable embedded samples")
    legs = []
    for (line, _, _), (start, end, _) in zip(sections, ranges(sections)):
        lengths = [math.dist(a, b) for a, b in pairwise(line)]
        scale = (end - start) / sum(lengths)
        for (a, b), length in zip(pairwise(line), lengths):
            legs.append((a, b, start, scale * length))
            start += scale * length

    def project(point):
        candidates = []
        for (x, y), (u, v), begin, span in legs:
            dx, dy = u - x, v - y
            fraction = ((point[0] - x) * dx + (point[1] - y) * dy) / (dx**2 + dy**2)
            fraction = max(0, min(1, fraction))
            distance = math.dist(point, (x + dx * fraction, y + dy * fraction))
            candidates.append((distance, begin + span * fraction))
        return min(candidates)

    intervals = []
    projected = [(point, *project(point)) for point in samples]
    for (a, distance_a, ma), (b, distance_b, mb) in pairwise(projected):
        if max(distance_a, distance_b) <= 30 and math.dist(a, b) <= 35 and 0 < abs(ma - mb) <= 35:
            lower = max(clip_range[0], min(ma, mb))
            upper = min(clip_range[1], max(ma, mb))
            if lower < upper:
                intervals.append((lower, upper))
    result = fixture.union(intervals)
    require(result, f"{path.name} has no eligible interval in {clip_range}")
    return {"expectedIntervalsM": result, "embeddedSamples": len(samples), "sha256": file_hash(path)}


def install_schema(mapping):
    def read(name):
        return (fixture.ROOT / "planning/development" / name).read_text(encoding="utf-8-sig")

    fixture.sql("IF OBJECT_ID(N'dbo.CrewTaskRoutes',N'U') IS NULL BEGIN\n"
                + read("RC4-BE-B2.routes.sql") + "\nEND;\n" + read("RC4-BE-B6.schema.sql"))
    if mapping == "r4":
        fixture.sql(read("RC4-ROUTE-SETUP.schema.sql"))


def seed_sources(sections, mapping):
    project = str(uuid4())
    route = str(uuid4())
    code = "B6POS-" + project[:8]
    commands = [f"""
SET XACT_ABORT ON;
BEGIN TRANSACTION;
INSERT dbo.Projects(Id,ProjectCode,Name,EngineeringUtmSrid,Status,CreatedAt)
VALUES('{project}','{code}','B6 Mission Positions Local',32648,2,SYSUTCDATETIME());
INSERT dbo.ProjectMembers(Id,ProjectId,UserId,RoleCode,ValidFrom,Status,IsPrimary)
VALUES(NEWID(),'{project}','{fixture.PM}','PM','2020-01-01',1,1),
      (NEWID(),'{project}','{fixture.OPERATOR}','DRONE_OPERATOR','2020-01-01',1,0);
INSERT dbo.Warranties(Id,ProjectId,HandoverDate,WarrantyStartDate,WarrantyEndDate,Scope,Status)
VALUES(NEWID(),'{project}','2020-01-01','2020-01-01','{PROJECT_WARRANTY}',1,2);
IF NOT EXISTS (SELECT 1 FROM dbo.DroneDevices WHERE Id='{fixture.DEVICE}')
    INSERT dbo.DroneDevices(Id,SerialNo,Status,Model)
    VALUES('{fixture.DEVICE}','B6-POSITIONS-DRONE',1,'B6 demo');
"""]
    if mapping == "legacy":
        points = sections[0][0] + [point for line, _, _ in sections[1:] for point in line[1:]]
        line = json.dumps(list(TO_WGS84.itransform(points)))
        commands.append(f"""
INSERT dbo.CrewTaskRoutes(ProjectId,Id,GeometryVersion,Centerline,WarrantyEndsAt)
VALUES('{project}','{route}','{GEOMETRY_VERSION}','{line}','{PROJECT_WARRANTY}T23:59:59+00:00');
""")
    selections = []
    for ordinal, ((points, width, reverse), (start, end, _)) in enumerate(zip(sections, ranges(sections))):
        section, version, segment_set, draft = [str(uuid4()) for _ in range(4)]
        geometry = ", ".join(f"{x:.9f} {y:.9f}" for x, y in (reversed(points) if reverse else points))
        length = section_length(points)
        metadata = json.dumps({"SourceKind": "COORDINATES", "SourceCrs": SRID, "StationOriginMeters": 0,
                               "ChangeReason": "B6 local source", "SurveyWidthMeters": width, "WidthProfile": [
                                   {"FromOffsetMeters": 0, "ToOffsetMeters": length, "WidthMeters": width}]})
        commands.append(f"""
INSERT dbo.RoadSections(Id,ProjectId,Code) VALUES('{section}','{project}','{code}-{ordinal}');
INSERT dbo.RoadSectionVersions(Id,RoadSectionId,VersionNo,IsCurrent,Geometry,EffectiveFrom,ChangeReason)
VALUES('{version}','{section}',1,1,geometry::STGeomFromText('LINESTRING ({geometry})',{SRID}),
       SYSUTCDATETIME(),N'B6 local source');
INSERT dbo.RoadSegmentSets(Id,RoadSectionVersionId,Status,PublishedBy,PublishedAt)
VALUES('{segment_set}','{version}','PUBLISHED','{fixture.PM}',SYSUTCDATETIME());
INSERT dbo.RoadSegments(Id,SegmentSetId,RoadSectionVersionId,Sequence,FromOffsetMeters,ToOffsetMeters)
VALUES(NEWID(),'{segment_set}','{version}',1,0,{length});
INSERT dbo.RoadGeometryDrafts(Id,ProjectId,RoadSectionId,RoadCode,Status,InputJson,OriginalCoordinatesJson,
    CreatedBy,UpdatedBy,CreatedAt,UpdatedAt)
VALUES('{draft}','{project}','{section}','{code}-{ordinal}','DRAFT','{metadata}','[]',
       '{fixture.PM}','{fixture.PM}',SYSUTCDATETIME(),SYSUTCDATETIME());
INSERT dbo.RoadGeometryMetadata(RoadSectionVersionId,SourceDraftId,InputJson,GeometryHash,ApprovedBy,ApprovedAt)
VALUES('{version}','{draft}','{metadata}',REPLICATE('a',64),'{fixture.PM}',SYSUTCDATETIME());
""")
        if mapping == "legacy":
            commands.append(f"""
INSERT dbo.CrewTaskRouteSections(ProjectId,RouteId,Ordinal,RoadSectionId,RoadSectionVersionId,
    FromM,ToM,WidthM,WarrantyEndsAt)
VALUES('{project}','{route}',{ordinal},'{section}','{version}',{start},{end},{width},
       '{PROJECT_WARRANTY}T23:59:59+00:00');
""")
        selections.append({"roadSectionId": section, "roadSectionVersionId": version,
                           "segmentSetId": segment_set, "reverseSection": reverse})
    fixture.sql("".join(commands) + "\nCOMMIT;")
    return project, route, selections


def route_details(api, mapping, sections):
    project, route, selections = seed_sources(sections, mapping)
    prefix = f"/projects/{project}"
    if mapping == "r4":
        created, _ = send(api, "POST", prefix + "/routes", PM, {"sections": selections},
                          key=str(uuid4()), status=201)
        route = str(UUID(created["routeId"]))
    shape, _ = send(api, "GET", f"{prefix}/routes/{route}", PM)
    require(not shape.get("requiredStrips"), "Unexpected route-level strips")
    require([(s["fromM"], s["toM"], s["widthM"]) for s in shape["sections"]] == list(ranges(sections)),
            "W39 sections do not match authoritative ranges and widths")
    counts, = fixture.sql(f"""
SELECT
    (SELECT COUNT(*) FROM dbo.DroneRouteStrips WHERE ProjectId='{project}' AND RouteId='{route}'),
    (SELECT COUNT(*) FROM dbo.DroneRouteMeasurePoints WHERE ProjectId='{project}' AND RouteId='{route}'),
    (SELECT COUNT(*) FROM dbo.DroneRouteProjectionProfiles WHERE ProjectId='{project}' AND RouteId='{route}');
""").strip().splitlines()
    require(list(map(int, counts.split())) == [0, 0, 0], "Unexpected legacy B6 setup rows")
    if mapping == "r4":
        pinned, = fixture.sql(f"""
SELECT COUNT(*) FROM dbo.ProjectRouteRevisions
WHERE ProjectId='{project}' AND RouteId='{route}' AND EngineeringUtmSrid={SRID} AND ISJSON(MeasuredVertices)=1;
""").strip().splitlines()
        require(int(pinned) == 1, "R4 did not persist authoritative measured vertices")
    return project, shape


class PositionMission(Mission):
    def __init__(self, api, project, shape, legs):
        self.api = api
        self.version = shape["geometryVersion"]
        self.ids = [str(uuid4()) for _ in legs]
        inputs = [{"legId": leg_id, "fromM": start, "toM": end, "stripId": position}
                  for leg_id, (start, end, position) in zip(self.ids, legs)]
        self.requested_legs = inputs
        body = {"routeId": shape["routeId"], "geometryVersion": self.version, "planMode": PLAN_MODE,
                "operatorId": fixture.OPERATOR, "legs": inputs, "verificationTargets": []}
        address = f"/projects/{project}/drone-missions"
        key = str(uuid4())
        offered, _ = send(api, "POST", address, PM, body, key=key, status=201)
        replay, _ = send(api, "POST", address, PM, body, key=key, status=201)
        require(replay == offered, "W32 replay returned a different mission")
        self.id = offered["missionId"]
        self.path = f"{address}/{self.id}"
        self.project = project
        mobile, _ = self.get(OP)
        require(mobile["planMode"] == PLAN_MODE and mobile["state"] == "OFFERED" and mobile["uploadTargetId"] == self.id,
                "Wrong Mobile mission mode/state/upload target")
        fields = ("legId", "fromM", "toM", "stripId")
        require(sorted(tuple(row[key] for key in fields) for row in mobile["legs"])
                == sorted(tuple(row[key] for key in fields) for row in inputs), "Mobile leg snapshot changed")
        require(mobile["route"]["geometryVersion"] == self.version
                and mobile["route"]["centerline"] == shape["centerline"], "M16 geometry differs from W39")
        fields = ("fromM", "toM", "widthM")
        require([tuple(row[key] for key in fields) for row in mobile["route"]["sections"]]
                == [tuple(row[key] for key in fields) for row in shape["sections"]], "M16 widths differ from W39")
        listing, _ = send(api, "GET", "/me/drone-missions", OP)
        require(any(item["missionId"] == self.id for item in listing["items"]), "OFFERED mission missing from M15")

    def accept(self):
        _, headers = self.get(OP)
        result, _ = send(self.api, "POST", self.path + "/response", OP,
                         {"decision": "ACCEPT", "droneId": fixture.DEVICE, "reason": None},
                         key=str(uuid4()), etag=valid_etag(headers))
        require(result["state"] == "ACCEPTED", "Mission was not accepted")

    def attach_asset(self, leg_id, path, sha256):
        video = upload(self.api, OP, self.project, self.id, path, sha256, "SURVEY_VIDEO", "video/mp4")
        payload = {"geometryVersion": self.version, "videoFileId": video}
        clip = self.attach(leg_id, payload)["clipId"]
        return payload, self.wait(clip)


def meters(intervals):
    return sum(end - start for start, end in intervals)


def run_media(mission, legs, evidence, coverage):
    mission.accept()
    clips = []
    for index, (position, file) in enumerate(MEDIA_SOURCE):
        case = evidence[file]
        leg_id = mission.ids[index]
        payload, clip = mission.attach_asset(leg_id, asset(file), case["sha256"])
        case.update(legId=leg_id, clip=clip)
        require(clip["state"] == "PASSED" and clip["legId"] == leg_id, f"{file}: {clip['state']} {clip.get('reason')}")
        db_row = db_clip(clip["clipId"])
        require(db_row.get("telemetryFileId") is None and db_row["isCurrent"], "Unexpected sidecar or stale clip")
        actual = [(span["fromM"], span["toM"]) for span in db_row["flown"]]
        case["actualIntervalsM"] = actual
        expected = case["expectedIntervalsM"]
        require(len(actual) == len(expected) and all(abs(x - y) <= 0.05
                for observed, target in zip(actual, expected) for x, y in zip(observed, target)),
                f"{file} expected {expected}, got {actual}")
        clips.append(actual)
        print(f"{position} {file} PASSED at {actual}", flush=True)
        progress, _ = send(mission.api, "GET", mission.path + "/coverage", OP)
        require({row["legId"] for row in progress["legs"]} == set(mission.ids[:index+1])
                and not progress["complete"], "M19 media slots are inconsistent")
        if index == 0:
            require({"stripId": "RIGHT_LANE", "fromM": legs[1][0], "toM": legs[1][1]} in progress["missingIntervals"],
                    "Left clip incorrectly resolved the Right slot")
            rejected = mission.attach(mission.ids[1], payload, status=409)
            require(rejected["code"] == "source_conflict", "Expected cross-slot duplicate source rejection")
    overlap = [(max(a, c), min(b, d)) for a, b in clips[0] for c, d in clips[1] if max(a, c) < min(b, d)]
    expected = round(meters(fixture.union([*overlap, *clips[2]])), 3)
    before, _ = mission.get()
    require(before["roadCoveredM"] == expected and before["roadWidthCoveredM"] == 0
            and not before["complete"], "GPS and PM width-review state are inconsistent")
    require({row["stripId"] for row in before["pendingStripReviews"]} == {position for position, _ in MEDIA_SOURCE},
            "Missing independent PM width review slots")
    mission.range(before["clips"][0]["videoFileId"])
    mission.confirm()
    after, _ = mission.get()
    coverage.update(roadCoveredM=before["roadCoveredM"], expectedIntersectionM=expected,
                    confirmedRoadWidthM=after["roadWidthCoveredM"], complete=after["complete"],
                    missingIntervals=after["missingIntervals"], pendingWidthReviews=after["pendingStripReviews"])
    require(after["roadWidthCoveredM"] == expected and not after["pendingStripReviews"]
            and after["complete"] == (legs[-1][1] == expected), "Width-review result differs from GPS")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--mapping", choices=("r4", "legacy"), default="r4")
    parser.add_argument("--preflight", action="store_true")
    args = parser.parse_args()
    report = {"mapping": args.mapping, "stack": STACK, "status": "RUNNING", "clips": {}}
    try:
        sections = canal_sections()
        first, second = list(ranges(sections))
        legs = [(*first[:2], "LEFT_LANE"), (*first[:2], "RIGHT_LANE"), (*second[:2], "CENTER")]
        for (_, file), leg in zip(MEDIA_SOURCE, legs):
            report["clips"][file] = embedded_oracle(asset(file), sections, leg)
        report["status"] = "PREFLIGHT"
        if args.preflight:
            return
        fixture.STACK = STACK
        api = BoundApi()
        require(api.url.hostname == api.storage.hostname == "127.0.0.1", "Smoke requires loopback-bound services")
        report.update(api=api.url.geturl(), storage=api.storage.geturl())
        install_schema(args.mapping)
        login(api, (PM, OP))
        project, shape = route_details(api, args.mapping, sections)
        mission = PositionMission(api, project, shape, legs)
        report.update(missionId=mission.id, routeId=shape["routeId"], projectId=project, legs=legs,
                      routeLevelB6SetupRows=0)
        report["coverage"] = {}
        print(f"{args.mapping} mission {mission.id} OFFERED", flush=True)
        run_media(mission, legs, report["clips"], report["coverage"])

        long_project, long_route = route_details(api, args.mapping, route_9km())
        long_mission = PositionMission(api, long_project, long_route,
                                       [(start, start + 3000, "CENTER") for start in (0, 3000, 6000)])
        report["nineKm"] = {"missionId": long_mission.id, "legs": long_mission.requested_legs,
                            "routeId": long_route["routeId"], "geometryVersion": long_route["geometryVersion"],
                            "widthRanges": list(ranges(route_9km())), "state": "OFFERED"}
        report["status"] = "PASS"
        print(f"{args.mapping} 9 km mission {long_mission.id} OFFERED", flush=True)
    except Exception as exc:
        report.update(status="FAIL", error=str(exc))
        raise
    finally:
        save(args.output, report)


if __name__ == "__main__":
    main()
