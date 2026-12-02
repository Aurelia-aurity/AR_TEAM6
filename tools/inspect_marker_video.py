"""Overlay the fixed janggu marker on a recording and export observed pixel corners."""

import argparse
import csv
import math
from contextlib import ExitStack
from pathlib import Path
from tempfile import TemporaryDirectory

import cv2
import numpy as np


def inspect(video, output):
    if output.exists():
        raise ValueError(f"Choose a new output directory: {output}")
    capture = cv2.VideoCapture(str(video))
    seen = total = 0
    try:
        fps = capture.get(cv2.CAP_PROP_FPS)
        ok, frame = capture.read()
        if not ok or not math.isfinite(fps) or fps <= 0:
            raise ValueError("Cannot read the video or its frame rate.")
        height, width = frame.shape[:2]
        dictionary = cv2.aruco.getPredefinedDictionary(cv2.aruco.DICT_4X4_50)
        params = cv2.aruco.DetectorParameters()
        params.cornerRefinementMethod = cv2.aruco.CORNER_REFINE_SUBPIX
        detector = cv2.aruco.ArucoDetector(dictionary, params)
        output.parent.mkdir(parents=True, exist_ok=True)
        with TemporaryDirectory(dir=output.parent) as temp, ExitStack() as handles:
            work = Path(temp) / "result"
            work.mkdir()
            writer = cv2.VideoWriter(str(work / "overlay.mp4"), cv2.VideoWriter_fourcc(*"mp4v"),
                                     fps, (width, height))
            handles.callback(writer.release)
            if not writer.isOpened():
                raise ValueError("Cannot create MP4 overlay.")
            with (work / "corners.csv").open("w", newline="", encoding="utf-8") as stream:
                rows = csv.writer(stream)
                coords = [f"{axis}{i}_px" for i in range(4) for axis in ("x", "y")]
                rows.writerow(["frame", "source_ms", "status", *coords])
                while ok:
                    corners, ids, _ = detector.detectMarkers(cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY))
                    indices = [] if ids is None else np.flatnonzero(ids.ravel() == 0)
                    values = [""] * 8
                    status = "missing"
                    if len(indices) == 1:
                        points = corners[indices[0]].reshape(4, 2)
                        values = points.ravel().round(3).tolist()
                        path = np.rint(points).astype(np.int32)
                        cv2.polylines(frame, [path], True, (60, 230, 80), 3, cv2.LINE_AA)
                        cv2.line(frame, tuple(path[0]), tuple(path[1]), (0, 200, 255), 4, cv2.LINE_AA)
                        cv2.circle(frame, tuple(path[0]), 7, (0, 100, 255), -1, cv2.LINE_AA)
                        status = "detected"
                        seen += 1
                    elif len(indices) > 1:
                        status = "ambiguous"
                    rows.writerow([total, round(capture.get(cv2.CAP_PROP_POS_MSEC), 3), status, *values])
                    cv2.rectangle(frame, (8, 8), (330, 50), (25, 25, 25), -1)
                    cv2.putText(frame, f"ID 0 | {status} | {total}", (18, 37),
                                cv2.FONT_HERSHEY_SIMPLEX, 0.75, (255, 255, 255), 2, cv2.LINE_AA)
                    writer.write(frame)
                    total += 1
                    ok, frame = capture.read()
            writer.release()
            work.rename(output)
    finally:
        capture.release()
    print(f"{seen}/{total} frames detected ({seen / total:.1%}); {width}x{height}, {fps:.3f} fps")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("video", type=Path)
    parser.add_argument("output", type=Path, help="New directory for the silent overlay and CSV")
    args = parser.parse_args()
    try:
        inspect(args.video, args.output)
    except (OSError, ValueError, cv2.error) as error:
        parser.exit(1, f"Video analysis failed: {error}\n")
