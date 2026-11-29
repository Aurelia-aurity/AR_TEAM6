"""Read one top-down 1280x720 grayscale frame per request; stdout is a binary protocol."""

import json
from pathlib import Path
import sys

import cv2
import numpy as np


def main():
    profile = Path(__file__).resolve().parents[1] / "docs/calibration/droidcam-primary-1280x720.json"
    calibration = json.loads(profile.read_text())
    matrix = np.array(calibration["camera_matrix"])
    distortion = np.array(calibration["distortion_coefficients"])
    width, height = calibration["image_size_px"]
    h = calibration["marker_side_m"] / 2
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
