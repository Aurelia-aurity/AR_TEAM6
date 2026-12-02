"""Generate a printable 300 DPI A4 ChArUco board with a 100 mm verification ruler."""

import argparse
import json
from pathlib import Path

import cv2
import numpy as np


def generate(output_png: Path, squares_x: int, squares_y: int, square_mm: float, marker_mm: float):
    dpi = 300
    mm_to_px = dpi / 25.4
    a4_w, a4_h = round(210 * mm_to_px), round(297 * mm_to_px)
    board_w = round(squares_x * square_mm * mm_to_px)
    board_h = round(squares_y * square_mm * mm_to_px)
    if board_w > a4_w - 120 or board_h > a4_h - 240:
        raise ValueError("Board dimensions exceed printable A4 margins.")

    dictionary = cv2.aruco.getPredefinedDictionary(cv2.aruco.DICT_4X4_50)
    board = cv2.aruco.CharucoBoard((squares_x, squares_y), square_mm / 1000.0, marker_mm / 1000.0, dictionary)
    board_img = board.generateImage((board_w, board_h), marginSize=0, borderBits=1)

    canvas = np.full((a4_h, a4_w), 255, dtype=np.uint8)
    x0 = (a4_w - board_w) // 2
    y0 = (a4_h - board_h) // 2 - round(8 * mm_to_px)
    canvas[y0:y0 + board_h, x0:x0 + board_w] = board_img

    # Draw a 100 mm scale bar near the bottom so the user can verify 100% print scale.
    bar_len = round(100 * mm_to_px)
    bar_x0 = (a4_w - bar_len) // 2
    bar_y = y0 + board_h + round(14 * mm_to_px)
    cv2.line(canvas, (bar_x0, bar_y), (bar_x0 + bar_len, bar_y), 0, 4)
    cv2.line(canvas, (bar_x0, bar_y - 16), (bar_x0, bar_y + 16), 0, 4)
    cv2.line(canvas, (bar_x0 + bar_len, bar_y - 16), (bar_x0 + bar_len, bar_y + 16), 0, 4)
    cv2.putText(canvas, "SCALE CHECK: 100 mm (Head A = TOP)", (bar_x0 - 40, bar_y + 52),
                cv2.FONT_HERSHEY_SIMPLEX, 0.9, 0, 2, cv2.LINE_AA)
    cv2.putText(canvas, "TOP / HEAD A DIRECTION", (x0, max(70, y0 - 24)),
                cv2.FONT_HERSHEY_SIMPLEX, 1.0, 0, 2, cv2.LINE_AA)

    output_png.parent.mkdir(parents=True, exist_ok=True)
    ok, encoded = cv2.imencode(".png", canvas)
    if not ok:
        raise RuntimeError("Failed to encode ChArUco PNG.")
    output_png.write_bytes(encoded.tobytes())

    snippet = {
        "placement_board": {
            "type": "charuco",
            "squares_x": squares_x,
            "squares_y": squares_y,
            "square_length_m": round(square_mm / 1000.0, 6),
            "marker_length_m": round(marker_mm / 1000.0, 6),
        }
    }
    print(f"Saved {output_png} ({a4_w}x{a4_h} px @ {dpi} DPI)")
    print("After measuring the printed square size, add to your calibration JSON:")
    print(json.dumps(snippet, indent=2))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=Path("output/charuco-5x7-32mm-a4.png"))
    parser.add_argument("--squares-x", type=int, default=5)
    parser.add_argument("--squares-y", type=int, default=7)
    parser.add_argument("--square-mm", type=float, default=32.0)
    parser.add_argument("--marker-mm", type=float, default=24.0)
    args = parser.parse_args()
    generate(args.output, args.squares_x, args.squares_y, args.square_mm, args.marker_mm)
