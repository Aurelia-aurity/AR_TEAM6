"""Read top-down grayscale frames at the profile resolution and reply in binary."""

import argparse
import json
from pathlib import Path
import sys

import cv2
import numpy as np


def main():
    default_profile = Path(__file__).resolve().parents[1] / "docs/calibration/droidcam-primary-1280x720.json"
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--profile", type=Path, default=default_profile, help="Live marker calibration JSON")
    parser.add_argument("--expected-size", nargs=2, type=int, metavar=("WIDTH", "HEIGHT"))
    args = parser.parse_args()
    calibration = json.loads(args.profile.read_text(encoding="utf-8"))
    size = calibration.get("image_size_px")
    if size is None:
        camera = calibration["camera"]
        size = (camera["frame_width_px"], camera["frame_height_px"])
    width, height = size
    if any(type(value) is not int or value <= 0 for value in size):
        raise ValueError("Marker calibration requires a positive integer frame width and height.")
    if args.expected_size is not None and args.expected_size != [width, height]:
        raise ValueError("The marker profile frame size differs from the Unity configuration.")

    matrix = np.asarray(calibration["camera_matrix"], dtype=float)
    distortion = np.asarray(calibration["distortion_coefficients"], dtype=float)
    if matrix.shape != (3, 3) or not np.isfinite(matrix).all() or matrix[0, 0] <= 0 or matrix[1, 1] <= 0:
        raise ValueError("Marker calibration requires a finite 3 x 3 camera matrix with positive focal lengths.")
    if distortion.shape != (5,) or not np.isfinite(distortion).all():
        raise ValueError("Marker calibration requires five finite pinhole distortion coefficients.")
    h = float(calibration["marker_side_m"]) / 2
    if not np.isfinite(h) or h <= 0:
        raise ValueError("Marker calibration requires a positive measured marker side in metres.")

    square = np.array([[-h, h, 0], [h, h, 0], [h, -h, 0], [-h, -h, 0]])
    axes = np.array([[0, 0, 0], [h, 0, 0], [0, h, 0], [0, 0, h]])
    params = cv2.aruco.DetectorParameters()
    params.cornerRefinementMethod = cv2.aruco.CORNER_REFINE_SUBPIX
    detector = cv2.aruco.ArucoDetector(cv2.aruco.getPredefinedDictionary(cv2.aruco.DICT_4X4_50), params)
    while True:
        raw = sys.stdin.buffer.read(width * height)
        if len(raw) != width * height:
            return
        corners, ids, _ = detector.detectMarkers(np.frombuffer(raw, np.uint8).reshape(height, width))
        matches = [] if ids is None else np.flatnonzero(ids.ravel() == 0)
        reply = b"\x00"
        if len(matches) == 1:
            observed = corners[matches[0]].reshape(4, 2)
            # IPPE orders the two planar solutions by increasing reprojection error.
            _, rotations, translations, _ = cv2.solvePnPGeneric(
                square, observed, matrix, distortion, flags=cv2.SOLVEPNP_IPPE_SQUARE)
            for rotation, translation in zip(rotations, translations):
                basis, _ = cv2.Rodrigues(rotation)
                if not np.all((square @ basis.T + translation.ravel())[:, 2] > 0):
                    continue
                if np.dot(basis[:, 2], translation.ravel()) >= 0:
                    continue
                pixels, _ = cv2.projectPoints(axes, rotation, translation, matrix, distortion)
                if np.isfinite(pixels).all():
                    # Same observation drives both the debug axes and the instrument.
                    # Camera-space marker origin, printed +Y (head A), +Z (table normal).
                    packet = np.concatenate((pixels.ravel(), translation.ravel(), basis[:, 1],
                                             basis[:, 2], matrix[[0, 1, 0, 1], [0, 1, 2, 2]], distortion))
                    reply = b"\x01" + packet.astype("<f4").tobytes()
                    break
        sys.stdout.buffer.write(reply)
        sys.stdout.buffer.flush()


if __name__ == "__main__":
    main()
