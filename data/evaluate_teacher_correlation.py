"""
Tính độ tương quan (Pearson r) và tỉ lệ khớp trạng thái (good/fair/bad) giữa điểm của hệ thống và điểm giáo viên.

Cách dùng:
    python data/evaluate_teacher_correlation.py data/evaluation_scores.csv

Cột bắt buộc trong CSV:
    id,text,teacher_score,system_score
(Tùy chọn thêm cột wav_path, notes)
"""

import csv
import math
import sys
from pathlib import Path


def classify(score: float, good: float = 80.0, fair: float = 55.0) -> str:
    if score >= good:
        return "good"
    if score >= fair:
        return "fair"
    return "bad"


def pearson_r(xs: list[float], ys: list[float]) -> float:
    n = len(xs)
    if n < 2:
        return 0.0
    mean_x = sum(xs) / n
    mean_y = sum(ys) / n
    num = sum((x - mean_x) * (y - mean_y) for x, y in zip(xs, ys))
    den_x = math.sqrt(sum((x - mean_x) ** 2 for x in xs))
    den_y = math.sqrt(sum((y - mean_y) ** 2 for y in ys))
    if den_x == 0 or den_y == 0:
        return 0.0
    return num / (den_x * den_y)


def main() -> None:
    if len(sys.argv) < 2:
        print("Cách dùng: python data/evaluate_teacher_correlation.py <duong_dan_csv>")
        sys.exit(1)

    csv_path = Path(sys.argv[1])
    if not csv_path.exists():
        print(f"Không tìm thấy file: {csv_path}")
        sys.exit(1)

    teacher_scores: list[float] = []
    system_scores: list[float] = []
    matched = 0

    with csv_path.open("r", encoding="utf-8-sig", newline="") as f:
        reader = csv.DictReader(f)
        for row in reader:
            t_raw = (row.get("teacher_score") or "").strip()
            s_raw = (row.get("system_score") or "").strip()
            if not t_raw or not s_raw:
                continue
            t = float(t_raw)
            s = float(s_raw)
            teacher_scores.append(t)
            system_scores.append(s)
            if classify(t) == classify(s):
                matched += 1

    n = len(teacher_scores)
    if n == 0:
        print("Không có dòng dữ liệu nào đủ cả teacher_score và system_score.")
        sys.exit(0)

    r = pearson_r(teacher_scores, system_scores)
    mae = sum(abs(t - s) for t, s in zip(teacher_scores, system_scores)) / n
    acc = 100.0 * matched / n

    print(f"Số mẫu đã đánh giá : {n}")
    print(f"Tương quan Pearson : {r:.4f}")
    print(f"Sai số tuyệt đối MAE: {mae:.2f} điểm")
    print(f"Tỉ lệ khớp nhãn    : {acc:.2f}% ({matched}/{n} mẫu cùng mức good/fair/bad)")


if __name__ == "__main__":
    main()
