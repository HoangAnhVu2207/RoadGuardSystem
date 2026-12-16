"""Create deterministic B6 test inputs without storing footage or location history."""
import json
from pathlib import Path
import subprocess
import sys

root = Path(sys.argv[1])
root.mkdir(parents=True, exist_ok=True)
coords = [[106.7, 10.8], [106.701, 10.8]]
(root / "route.geojson").write_text(json.dumps({
    "type": "Feature", "properties": {},
    "geometry": {"type": "LineString", "coordinates": coords}
}), encoding="utf-8")
(root / "track.srt").write_text("".join(
    f"{i+1}\n00:00:{i:02},000 --> 00:00:{i+1:02},000\nGPS({106.7+i/10000:.4f}, 10.8)\n\n"
    for i in range(11)), encoding="utf-8")


def ffmpeg(*args):
    subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-y", *args], cwd=root, check=True)


ffmpeg("-f", "lavfi", "-i", "testsrc2=duration=11:size=640x360:rate=25",
       "-c:v", "libx264", "-preset", "ultrafast", "-crf", "15", "-threads", "1", "no-gps.mp4")
ffmpeg("-i", "no-gps.mp4", "-i", "track.srt", "-c:v", "copy", "-c:s", "mov_text", "gps.mp4")
ffmpeg("-i", "gps.mp4", "-map", "0", "-c", "copy", "-f", "mov", "renamed.mp4")
