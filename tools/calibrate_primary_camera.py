"""Estimate a pinhole calibration from raw images of the project's printed board."""

import argparse
import json
from pathlib import Path

import cv2
import numpy as np


def calibrate(record, folder):
    camera = record["camera"]
    for key in ("logical_id", "phone_model", "lens", "input_path", "zoom"):
        if not str(camera.get(key) or "").strip():
            raise ValueError(f"Missing camera setting: {key}")
    size = (camera["frame_width_px"], camera["frame_height_px"])
    if any(type(value) is not int or value <= 0 for value in size):
        raise ValueError("Enter the actual width and height of the raw frames.")
    if camera["clockwise_display_rotation_deg"] not in (0, 90, 180, 270):
        raise ValueError("Record the display rotation in quarter turns.")
    for key in ("flip_vertical_before_rotation", "input_already_undistorted"):
        if type(camera.get(key)) is not bool:
            raise ValueError(f"Record true or false for {key}.")

    board = record["board"]
    grid = tuple(board["inner_corners"])
    if grid != (9, 6):
        raise ValueError("The supplied board has 9 by 6 inner corners.")
    spans = np.array([board["measured_five_columns_mm"], board["measured_five_rows_mm"]], dtype=float)
    if not np.isfinite(spans).all() or (spans <= 0).any():
        raise ValueError("Measure five adjacent squares along each board axis in millimetres.")
    points = np.zeros((grid[0] * grid[1], 3), np.float32)
    points[:, :2] = np.mgrid[:grid[0], :grid[1]].T.reshape(-1, 2) * (spans / 5000)

    views, filenames, skipped = [], [], []
    for path in sorted(folder.iterdir()):
        if not path.is_file() or path.suffix.lower() not in {".png", ".jpg", ".jpeg"}:
            continue
        pixels = np.fromfile(path, np.uint8)
        gray = cv2.imdecode(pixels, cv2.IMREAD_GRAYSCALE | cv2.IMREAD_IGNORE_ORIENTATION) if pixels.size else None
        if gray is None or gray.shape[::-1] != size:
            raise ValueError(f"{path.name}: unreadable or different raw frame size (expected {size}).")
        found, corners = cv2.findChessboardCornersSB(gray, grid)
        if found:
            views.append(corners)
            filenames.append(path.name)
        else:
            skipped.append(path.name)
    if len(views) < 3:
        raise ValueError(f"Detected the full board in {len(views)} views. Supply varied views; aim for 10-15.")

    # A rectified input uses the effective intrinsics of that stream and zero distortion.
    flags = 0
    if camera["input_already_undistorted"]:
        flags = cv2.CALIB_ZERO_TANGENT_DIST | cv2.CALIB_FIX_K1 | cv2.CALIB_FIX_K2 | cv2.CALIB_FIX_K3
    rms, matrix, distortion, rotations, translations = cv2.calibrateCamera(
        [points] * len(views), views, size, None, None, flags=flags
    )
    errors = {}
    for name, observation, rotation, translation in zip(filenames, views, rotations, translations):
        projected, _ = cv2.projectPoints(points, rotation, translation, matrix, distortion)
        errors[name] = float(np.sqrt(np.mean(np.sum((projected - observation) ** 2, axis=2))))
    return {
        "status": "candidate", "camera": camera, "board": board,
        "coordinate_space": "raw input pixels, before display rotation and mirror",
        "camera_matrix": matrix.tolist(), "distortion_model": "opencv_pinhole_k1_k2_p1_p2_k3",
        "distortion_coefficients": distortion.ravel().tolist(),
        "rms_reprojection_px": rms, "per_view_rms_px": errors, "skipped_images": skipped,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("record", type=Path, help="Completed copy of capture-template.json")
    parser.add_argument("frames", type=Path, help="Directory of raw PNG or JPEG board frames")
    parser.add_argument("output", type=Path, help="New JSON file for the candidate calibration")
    args = parser.parse_args()
    try:
        record = json.loads(args.record.read_text(encoding="utf-8-sig"))
        result = calibrate(record, args.frames)
        payload = json.dumps(result, ensure_ascii=False, indent=2, allow_nan=False)
        with args.output.open("x", encoding="utf-8") as output:
            output.write(payload + "\n")
    except (OSError, ValueError, KeyError, TypeError, cv2.error) as error:
        parser.exit(1, f"Calibration failed: {error}\n")
    print(f"Used {len(result['per_view_rms_px'])} views. RMS {result['rms_reprojection_px']:.3f} px.")


if __name__ == "__main__":
    main()
