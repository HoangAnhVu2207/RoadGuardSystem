"""Run B6 media cases against the owned local Compose stack."""
import argparse
import http.client
import json
import sys
import tempfile
import threading
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from urllib.parse import urlsplit
from uuid import uuid4

from b6_local_fixture import (CANAL, DS2, DEVICE, LEGS, OPERATOR, PROJECT, SHORT, VERSION,
                              container, docker, embedded_oracle, media_path, routes, sql,
                              stable, timeline, union, write_sidecar)

sys.path.insert(0, str(Path(__file__).resolve().parent / "real-ai-seed"))
from real_flow_api import Api, file_hash, require, save, upload, valid_etag


class BoundApi(Api):
    def __init__(self):
        name = container("api")
        api_host, api_port = docker("port", name, "8080/tcp").strip().rsplit(":", 1)
        storage_host, storage_port = docker("port", container("minio"), "9000/tcp").strip().rsplit(":", 1)
        self.url = urlsplit(f"http://{api_host}:{api_port}")
        self.storage = urlsplit(f"http://{storage_host}:{storage_port}")
        self.status_counts = {}
        self.sessions = {}

    def put(self, url, data):
        signed = urlsplit(url)
        require((signed.scheme, signed.netloc) == (self.storage.scheme, self.storage.netloc)
                and signed.query and not signed.fragment, "Signed URL did not target this Compose MinIO")
        conn = http.client.HTTPConnection(self.storage.hostname, self.storage.port, timeout=120)
        try:
            conn.request("PUT", signed.path + "?" + signed.query, data, {"Host": signed.netloc})
            result = conn.getresponse()
            result.read()
            require(result.status == 200, f"MinIO PUT HTTP {result.status}")
            return valid_etag(result.headers)
        finally:
            conn.close()


PM = "pm-kenh-dong"
OP = "operator-kenh-dong"
OTHER = "operator-duong-so-2"
PREFIX = f"/projects/{PROJECT}"
TERMINAL = {"PASSED", "GPS_GAP", "SUPPLEMENT_REQUIRED", "SYSTEM_ERROR"}


def login(api, actors=(PM, OP, OTHER)):
    credentials = json.loads(docker("exec", container("api"), "cat", "/handoff/demo-accounts.json"))
    for actor in actors:
        user = next(row for row in credentials if row["key"] == actor)
        response, _ = api.request(actor + " login", "POST", "/auth/login",
                                  {"email": user["email"], "password": user["password"]})
        api.remember(actor, response)


def send(api, method, path, role, body=None, *, key=None, etag=None, status=200):
    return api.request(path, method, path, body, token=role, idem=key, etag=etag, statuses=(status,))


def offer(api, route, legs):
    route_id = stable(route)
    shape, _ = send(api, "GET", f"{PREFIX}/routes/{route_id}", PM)
    require(shape["geometryVersion"] == VERSION, "wrong route geometry version")
    leg_ids = [str(uuid4()) for _ in legs]
    body = {"routeId": route_id, "operatorId": OPERATOR, "geometryVersion": VERSION, "verificationTargets": [],
            "legs": [{"legId": leg, "fromM": a, "toM": b, "stripId": strip}
                     for leg, (a, b, strip) in zip(leg_ids, legs)]}
    result, _ = send(api, "POST", PREFIX + "/drone-missions", PM, body, key=str(uuid4()), status=201)
    mission = result["missionId"]
    require(result["state"] == "OFFERED" and len(result["legs"]) == len(legs), "incorrect offered legs")
    return PREFIX + "/drone-missions/" + mission, mission, leg_ids


class Mission:
    def __init__(self, api, route="short", legs=LEGS):
        self.api = api
        self.route = route
        self.legs = legs
        self.path, self.id, self.ids = offer(api, route, legs)
        details, headers = self.get(OP)
        require(details["uploadTargetId"] == self.id, "wrong upload target")
        send(api, "GET", self.path + "/eligible-drones", OP)
        result, _ = send(api, "POST", self.path + "/response", OP,
                         {"decision": "ACCEPT", "droneId": DEVICE, "reason": None},
                         key=str(uuid4()), etag=valid_etag(headers))
        require(result["state"] == "ACCEPTED", "mission was not accepted")

    def get(self, role=PM):
        return send(self.api, "GET", self.path, role)

    def files(self, video, telemetry, *, intake_key=None):
        body = {"geometryVersion": VERSION, "videoFileId": upload(
            self.api, OP, PROJECT, self.id, video, file_hash(video), "SURVEY_VIDEO", "video/mp4", intake_key=intake_key)}
        if telemetry:
            body["telemetryFileId"] = upload(self.api, OP, PROJECT, self.id, telemetry, file_hash(telemetry),
                                             "TELEMETRY", "application/x-subrip")
        return body

    def attach(self, leg, body, *, role=OP, etag=None, key=None, status=202):
        current = etag or valid_etag(self.get(OP)[1])
        return send(self.api, "POST", f"{self.path}/legs/{leg}/clips", role, body,
                    key=key or str(uuid4()), etag=current, status=status)[0]

    def wait(self, clip_id):
        until = time.monotonic() + 150
        while time.monotonic() < until:
            detail, _ = self.get()
            clip = next(clip for clip in detail["clips"] if clip["clipId"] == clip_id)
            if clip["state"] in TERMINAL:
                require(detail["aiState"] == "NOT_CONNECTED", "unexpected B6 AI state")
                progress, _ = send(self.api, "GET", self.path + "/coverage", OP)
                require(any(row["clipId"] == clip_id for row in progress["legs"]), "missing Mobile clip")
                return clip
            time.sleep(1)
        raise RuntimeError(f"worker did not finish clip {clip_id}")

    def confirm(self, role=PM, status=200):
        before, headers = self.get()
        ids = [review["reviewId"] for review in before["pendingStripReviews"]]
        require(ids, "no width review IDs")
        return send(self.api, "POST", self.path + "/strip-confirmations", role, {"reviewIds": ids},
                    key=str(uuid4()), etag=valid_etag(headers), status=status)[0]

    def supplement(self, leg):
        etag = valid_etag(self.get()[1])
        key = str(uuid4())
        address = self.path + "/supplements"
        body = {"legIds": [leg], "reason": "B6 coverage acceptance"}
        result, _ = send(self.api, "POST", address, PM, body, key=key, etag=etag)
        replay, _ = send(self.api, "POST", address, PM, body, key=key, etag=etag)
        require(result == replay, "supplement replay changed")
        return result

    def coverage(self, distance, width, complete):
        row = self.get()[0]
        actual = (row["roadCoveredM"], row["roadWidthCoveredM"], row["complete"])
        require(actual == (distance, width, complete), f"GPS/width/complete was {actual}, expected {(distance, width, complete)}")
        return row

    def range(self, file_id):
        connection = http.client.HTTPConnection(self.api.url.hostname, self.api.url.port, timeout=20)
        try:
            connection.request("GET", f"/api/v1/files/{file_id}/content",
                               headers={"Authorization": "Bearer " + self.api.bearer(PM), "Range": "bytes=0-1023"})
            response = connection.getresponse()
            require(response.status == 206 and len(response.read()) == 1024
                    and response.headers.get("Content-Range", "").startswith("bytes 0-1023/"),
                    f"PM Range HTTP {response.status}")
        finally:
            connection.close()


def short_inputs():
    return [media_path(SHORT, f"KD-V-{i:02}-DJI_0166.mp4") for i in range(1, 6)]


def local_sidecar(asset, folder, meters, *, gap=False):
    points = dict(routes()["short"][0])
    samples = [points[m] if m is not None else (points[16][0], points[16][1] + .001) for m in meters]
    return write_sidecar(asset, folder, timeline(asset), samples, gap)


def submit(mission, leg, asset, sidecar=None, replacement=None):
    body = mission.files(asset, sidecar)
    if replacement:
        body["replacesClipId"] = replacement
    clip = mission.attach(leg, body)["clipId"]
    return mission.wait(clip)


def expected_short(mission, videos, folder, order, mode=None):
    clips = {}
    for i in order:
        a, b, _ = mission.legs[i]
        samples = [15, 16, None, 17, 18, 19] if mode == "missing" and i == 2 else range(a, b + 1)
        srt = local_sidecar(videos[i], folder / f"leg-{i+1}", samples, gap=(mode == "gap" and i == 2))
        clips[i] = submit(mission, mission.ids[i], videos[i], srt)
        target = "GPS_GAP" if mode == "gap" and i == 2 else "PASSED"
        require(clips[i]["state"] == target, f"leg {i+1}: {clips[i]['state']} ({clips[i].get('reason')})")
    return clips


def db_clip(clip_id):
    # Clip identifiers are generated by the API as UUIDs. Read-only evidence.
    from uuid import UUID
    value = str(UUID(clip_id))
    return json.loads(sql(f"""
SELECT State state, Generation generation, IsCurrent isCurrent, TelemetryFileId telemetryFileId,
       JSON_QUERY(Flown) flown
FROM dbo.DroneMissionClips WHERE Id='{value}' FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;
""").strip())


def embedded(api, route, files):
    result = []
    for source in files:
        path = media_path(CANAL if route == "canal" else DS2, source)
        expected = embedded_oracle(path, route)
        mission = Mission(api, route, [(0, 100, "A")])
        clip = submit(mission, mission.ids[0], path)
        db = db_clip(clip["clipId"])
        record = dict(file=path.name, sha256=file_hash(path), expected=expected, missionId=mission.id,
                      clip=clip, actual=mission.get()[0]["roadCoveredM"], intervals=db.get("flown", []))
        result.append(record)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--offer-only", action="store_true")
    parser.add_argument("--cases", nargs="+", type=int, choices=range(1, 13))
    args = parser.parse_args()
    api = BoundApi()
    login(api)
    report = {"api": api.url.geturl(), "storage": api.storage.geturl(), "projectId": PROJECT, "cases": {}}
    if args.offer_only:
        path, mission, ids = offer(api, "short", LEGS)
        listing = send(api, "GET", "/me/drone-missions", OP)[0]
        require(any(item["missionId"] == mission and item["state"] == "OFFERED" for item in listing["items"]),
                "OFFERED mission missing from M15")
        report.update(missionId=mission, detail="/api/v1" + path, legIds=ids, droneId=DEVICE, state="OFFERED")
        save(args.output, report)
        print(mission, "OFFERED", flush=True)
        return
    assets = short_inputs()
    report["inputs"] = {path.name: file_hash(path) for path in assets}

    with tempfile.TemporaryDirectory(prefix="roadguard-b6-") as scratch:
        folder = Path(scratch)
        contexts = {}
        for case in args.cases or range(1, 13):
            evidence = {}
            result = report["cases"][f"B6-{case:02}"] = {"status": "RUNNING", "evidence": evidence}
            start = time.monotonic()
            try:
                if case in (10, 11):
                    route, files = (("canal", ["KD-C-01-DJI_0164.mp4", "KD-C-01-DJI_0165.mp4"]) if case == 10
                                    else ("ds2", ["DS2-04-DJI_0151-01.mp4", "DS2-04-11234-01.mp4"]))
                    records = embedded(api, route, files)
                    evidence["clips"] = records
                    for entry in records:
                        expected = entry["expected"]
                        require(expected["state"] == entry["clip"]["state"],
                                f"{entry['file']} expected {expected['state']}, got {entry['clip']['state']}")
                        require(expected["state"] == "PASSED" and abs(expected["coveredM"] - entry["actual"]) <= .1,
                                f"{entry['file']} telemetry or independent coverage check failed")
                    if case == 11:
                        combined = union((r["fromM"], r["toM"]) for clip in records for r in clip["intervals"])
                        evidence["unionM"] = sum(b-a for a, b in combined)
                        require(evidence["unionM"] <= 100, "overlap inflated total")
                        # Give each leg an exclusive endpoint and verify overlap on a single API mission.
                        ranges = [(0, 90, "A"), (10, 100, "A")]
                        overlap = Mission(api, route, ranges)
                        clipped = []
                        for leg, (a, b, _), entry in zip(overlap.ids, ranges, records):
                            clip = submit(overlap, leg, media_path(DS2, entry["file"]))
                            require(clip["state"] == "PASSED", f"overlap leg failed: {clip['state']}")
                            clipped.extend((max(a, start), min(b, end)) for start, end in entry["expected"]["intervalsM"]
                                           if max(a, start) < min(b, end))
                        union_m = sum(b-a for a, b in union(clipped))
                        actual = overlap.get()[0]["roadCoveredM"]
                        evidence.update(overlapMissionId=overlap.id, expectedOverlapMissionM=union_m,
                                        actualOverlapMissionM=actual)
                        require(abs(union_m - actual) <= .1 and actual <= 100,
                                f"overlap mission counted {actual} m, expected {union_m:.3f} m")
                else:
                    if case in (4, 6):
                        require(case - 1 in contexts, f"B6-{case-1:02} prerequisite did not pass")
                        mission, clips = contexts[case - 1]
                    else:
                        mission = Mission(api, "two-strips", [*LEGS, (3, 7, "B")]) if case == 12 else Mission(api)
                    evidence["missionId"] = mission.id
                    case_folder = folder / str(case)
                    if case == 1:
                        expected_short(mission, assets, case_folder, [0])
                        evidence["coverage"] = mission.coverage(10, 0, False)
                    elif case == 2:
                        clips = expected_short(mission, assets, case_folder, [0, 3, 1, 2])
                        coverage = mission.coverage(22, 0, False)
                        require(sorted(cell["coveredM"] for cell in coverage["coverage"]) == [3, 4, 5, 10],
                                "computed section lengths differ")
                        mission.range(clips[0]["videoFileId"])
                        mission.confirm()
                        evidence["coverage"] = mission.coverage(22, 22, True)
                    elif case == 3:
                        clips = expected_short(mission, assets, case_folder, range(4), "missing")
                        mission.confirm()
                        coverage = mission.coverage(21, 21, False)
                        require(coverage["missingIntervals"] == [{"stripId": "A", "fromM": 16, "toM": 17}],
                                "unexpected missing interval")
                        evidence["coverage"] = coverage
                        contexts[case] = mission, clips
                    elif case == 4:
                        child, = mission.supplement(mission.ids[2])["supplementLegs"]
                        require((child["fromM"], child["toM"]) == (16, 17), "wrong supplement range")
                        sidecar = local_sidecar(assets[4], case_folder, [16, 17])
                        require(submit(mission, child["legId"], assets[4], sidecar)["state"] == "PASSED",
                                "child clip did not pass")
                        mission.coverage(22, 21, False)
                        mission.confirm()
                        evidence["coverage"] = mission.coverage(22, 22, True)
                    elif case == 5:
                        clips = expected_short(mission, assets, case_folder, range(4), "gap")
                        require(clips[2]["reason"] == "GPS_COVERAGE_GAP", "wrong timeline error")
                        evidence["coverage"] = mission.coverage(18, 0, False)
                        contexts[case] = mission, clips
                    elif case == 6:
                        mission.supplement(mission.ids[2])
                        hint, = mission.get(OP)[0]["supplements"]
                        require(hint["action"] == "REPLACE_TELEMETRY", "wrong supplement action")
                        old = clips[2]["clipId"]
                        sidecar = local_sidecar(assets[2], case_folder, range(15, 20))
                        new = submit(mission, mission.ids[2], assets[2], sidecar, old)
                        previous, current = db_clip(old), db_clip(new["clipId"])
                        require(new["videoFileId"] == clips[2]["videoFileId"] and current["isCurrent"]
                                and not previous["isCurrent"] and current["generation"] == previous["generation"] + 1,
                                "replacement video or generation mismatch")
                        evidence["coverage"] = mission.coverage(22, 0, False)
                        require({row["clipId"] for row in evidence["coverage"]["clips"] if row["legId"] != mission.ids[2]}
                                == {clips[i]["clipId"] for i in (0, 1, 3)}, "other clips changed")
                    elif case == 7:
                        payloads = [mission.files(assets[i], local_sidecar(assets[i], case_folder / str(i),
                                    range(LEGS[i][0], LEGS[i][1] + 1))) for i in range(2)]
                        etag = valid_etag(mission.get(OP)[1])
                        keys = [str(uuid4()), str(uuid4())]
                        barrier = threading.Barrier(2)
                        def race(i):
                            barrier.wait(timeout=10)
                            return api.request("Race M18", "POST", f"{mission.path}/legs/{mission.ids[i]}/clips",
                                               payloads[i], token=OP, etag=etag, idem=keys[i], statuses=(202, 412))
                        with ThreadPoolExecutor(2) as executor:
                            responses = list(executor.map(race, range(2)))
                        winner, = [i for i, (body, _) in enumerate(responses) if "clipId" in body]
                        loser = 1 - winner
                        winning = responses[winner][0]["clipId"]
                        require(mission.attach(mission.ids[winner], payloads[winner], etag=etag, key=keys[winner])["clipId"]
                                == winning, "winning replay changed")
                        retried = mission.attach(mission.ids[loser], payloads[loser])["clipId"]
                        evidence["clipIds"] = [mission.wait(clip)["clipId"] for clip in (winning, retried)]
                    elif case in (8, 9):
                        sidecar = local_sidecar(assets[0], case_folder, range(11))
                        clip = submit(mission, mission.ids[0], assets[0], sidecar)
                        payload = {"videoFileId": clip["videoFileId"], "geometryVersion": VERSION}
                        if case == 8:
                            second = case_folder / "renamed.mp4"
                            import shutil
                            shutil.copyfile(assets[0], second)
                            payload["videoFileId"] = mission.files(second, None, intake_key=str(uuid4()))["videoFileId"]
                            rejected = mission.attach(mission.ids[1], payload, status=409)
                            require(rejected.get("code") == "source_conflict", "wrong duplicate conflict")
                            evidence["coverage"] = mission.coverage(10, 0, False)
                        else:
                            send(api, "GET", mission.path, OTHER, status=403)
                            mission.attach(mission.ids[1], payload, role=OTHER, status=403)
                            mission.confirm(OP, status=403)
                            mission.coverage(10, 0, False)
                            mission.range(clip["videoFileId"])
                            mission.confirm()
                            evidence["coverage"] = mission.coverage(10, 10, False)
                    elif case == 12:
                        expected_short(mission, assets, case_folder, range(4))
                        before = mission.coverage(18, 0, False)
                        require(sum(row["requiredM"] for row in before["coverage"]) == 26, "wrong strip-meters")
                        clip, = expected_short(mission, assets, case_folder, [4]).values()
                        require(clip["state"] == "PASSED", "strip B was not covered")
                        mission.coverage(22, 0, False)
                        mission.confirm()
                        evidence["coverage"] = mission.coverage(22, 22, True)
                result["status"] = "PASS"
            except (AssertionError, KeyError, OSError, RuntimeError, ValueError) as error:
                result.update(status="FAIL", error=str(error))
            result["seconds"] = round(time.monotonic() - start, 1)
            save(args.output, report)
            print(f"B6-{case:02}", result["status"], result.get("error", ""), flush=True)
    if any(result["status"] != "PASS" for result in report["cases"].values()):
        raise SystemExit(1)


if __name__ == "__main__":
    main()
