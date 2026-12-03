"""Read top-down grayscale frames at the profile resolution and reply in binary."""

import argparse
import json
from pathlib import Path
import sys

import cv2
import numpy as np


def _reprojection_rmse(object_points, image_points, rvec, tvec, matrix, distortion):
    projected, _ = cv2.projectPoints(object_points, rvec, tvec, matrix, distortion)
    diff = projected.reshape(-1, 2) - image_points.reshape(-1, 2)
    return float(np.sqrt(np.mean(np.sum(diff * diff, axis=1))))


def _is_pose_outlier(prev_normal, prev_tvec, normal, tvec, rmse, max_reproj_error_px, rejected_streak):
    """Reject sudden normal-flip or pose-jump spikes when accompanied by elevated reprojection error."""
    if prev_normal is None or prev_tvec is None or rejected_streak >= 3:
        return False
    cos_angle = float(np.clip(np.dot(prev_normal, normal), -1.0, 1.0))
    angle_deg = float(np.degrees(np.arccos(cos_angle)))
    pos_jump_m = float(np.linalg.norm(tvec - prev_tvec))
    elevated_error = rmse > (max_reproj_error_px * 0.45)
    return (angle_deg > 35.0 or pos_jump_m > 0.25) and elevated_error


def _build_packet(axes, rvec, tvec, basis, matrix, distortion, reproj_rmse):
    pixels, _ = cv2.projectPoints(axes, rvec, tvec, matrix, distortion)
    if not np.isfinite(pixels).all():
        return None
    packet = np.concatenate((
        pixels.ravel(),
        tvec.ravel(),
        basis[:, 1],
        basis[:, 2],
        matrix[[0, 1, 0, 1], [0, 1, 2, 2]],
        distortion,
        np.array([reproj_rmse], dtype=float),
    ))
    return b"\x01" + packet.astype("<f4").tobytes()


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

    max_reproj_error_px = float(calibration.get("max_reproj_error_px", 3.0))
    if not np.isfinite(max_reproj_error_px) or max_reproj_error_px <= 0:
        raise ValueError("max_reproj_error_px must be a positive finite number.")

    board_cfg = calibration.get("placement_board")
    dictionary = cv2.aruco.getPredefinedDictionary(cv2.aruco.DICT_4X4_50)

    if isinstance(board_cfg, dict) and board_cfg.get("type") == "charuco":
        squares_x = int(board_cfg["squares_x"])
        squares_y = int(board_cfg["squares_y"])
        square_m = float(board_cfg["square_length_m"])
        marker_m = float(board_cfg["marker_length_m"])
        if squares_x < 3 or squares_y < 3 or square_m <= 0 or marker_m <= 0 or marker_m >= square_m:
            raise ValueError("Invalid ChArUco placement_board configuration.")
        board = cv2.aruco.CharucoBoard((squares_x, squares_y), square_m, marker_m, dictionary)
        charuco_params = cv2.aruco.CharucoParameters()
        detector_params = cv2.aruco.DetectorParameters()
        detector_params.cornerRefinementMethod = cv2.aruco.CORNER_REFINE_SUBPIX
        charuco_detector = cv2.aruco.CharucoDetector(board, charuco_params, detector_params)
        center_x = squares_x * square_m * 0.5
        center_y = squares_y * square_m * 0.5
        axis_len = min(center_x, center_y, 0.05)
        axes = np.array([[0, 0, 0], [axis_len, 0, 0], [0, axis_len, 0], [0, 0, axis_len]])
        prev_normal = None
        prev_tvec = None
        rejected_streak = 0

        while True:
            raw = sys.stdin.buffer.read(width * height)
            if len(raw) != width * height:
                return
            gray = np.frombuffer(raw, np.uint8).reshape(height, width)
            charuco_corners, charuco_ids, _, _ = charuco_detector.detectBoard(gray)
            reply = b"\x00"
            if charuco_corners is not None and charuco_ids is not None and len(charuco_ids) >= 6:
                obj_pts, img_pts = board.matchImagePoints(charuco_corners, charuco_ids)
                if obj_pts is not None and len(obj_pts) >= 6:
                    centered = obj_pts.reshape(-1, 3).copy()
                    centered[:, 0] -= center_x
                    centered[:, 1] = center_y - centered[:, 1]
                    ok, rvec, tvec = cv2.solvePnP(
                        centered, img_pts, matrix, distortion, flags=cv2.SOLVEPNP_SQPNP
                    )
                    if ok:
                        basis, _ = cv2.Rodrigues(rvec)
                        tvec_flat = tvec.ravel()
                        transformed_z = (centered @ basis.T + tvec_flat)[:, 2]
                        if np.all(transformed_z > 0) and np.dot(basis[:, 2], tvec_flat) < 0:
                            rmse = _reprojection_rmse(centered, img_pts, rvec, tvec, matrix, distortion)
                            if rmse <= max_reproj_error_px:
                                normal = basis[:, 2]
                                if _is_pose_outlier(prev_normal, prev_tvec, normal, tvec_flat, rmse, max_reproj_error_px, rejected_streak):
                                    rejected_streak += 1
                                else:
                                    built = _build_packet(axes, rvec, tvec, basis, matrix, distortion, rmse)
                                    if built is not None:
                                        prev_normal = normal.copy()
                                        prev_tvec = tvec_flat.copy()
                                        rejected_streak = 0
                                        reply = built
            sys.stdout.buffer.write(reply)
            sys.stdout.buffer.flush()
        return

    h = float(calibration["marker_side_m"]) / 2
    if not np.isfinite(h) or h <= 0:
        raise ValueError("Marker calibration requires a positive measured marker side in metres.")

    square = np.array([[-h, h, 0], [h, h, 0], [h, -h, 0], [-h, -h, 0]])
    axes = np.array([[0, 0, 0], [h, 0, 0], [0, h, 0], [0, 0, h]])
    params = cv2.aruco.DetectorParameters()
    params.cornerRefinementMethod = cv2.aruco.CORNER_REFINE_SUBPIX
    detector = cv2.aruco.ArucoDetector(dictionary, params)
    prev_normal = None
    prev_tvec = None
    rejected_streak = 0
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
                tvec_flat = translation.ravel()
                if not np.all((square @ basis.T + tvec_flat)[:, 2] > 0):
                    continue
                if np.dot(basis[:, 2], tvec_flat) >= 0:
                    continue
                rmse = _reprojection_rmse(square, observed, rotation, translation, matrix, distortion)
                if rmse > max_reproj_error_px:
                    continue
                normal = basis[:, 2]
                if _is_pose_outlier(prev_normal, prev_tvec, normal, tvec_flat, rmse, max_reproj_error_px, rejected_streak):
                    rejected_streak += 1
                    continue
                built = _build_packet(axes, rotation, translation, basis, matrix, distortion, rmse)
                if built is not None:
                    # Same observation drives both the debug axes and the instrument.
                    # Camera-space marker origin, printed +Y (head A), +Z (table normal).
                    prev_normal = normal.copy()
                    prev_tvec = tvec_flat.copy()
                    rejected_streak = 0
                    reply = built
                    break
        sys.stdout.buffer.write(reply)
        sys.stdout.buffer.flush()


if __name__ == "__main__":
    main()
