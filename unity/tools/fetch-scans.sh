#!/usr/bin/env bash
# Качает фотосканы CC0 с ambientCG по списку tools/scans.txt в unity/Scans/<класс>/ и пишет tile.txt.
# Запуск из каталога unity/: tools/fetch-scans.sh [разрешение: 1K|2K, по умолчанию 2K]
# Сборка (SpikeBuild.CreateMaterials → ScanPack) берёт скан класса, если он лежит в Scans/<класс>/.
set -euo pipefail
cd "$(dirname "$0")/.."
res="${1:-2K}"
case "$res" in 1K|2K) ;; *) echo "разрешение: 1K или 2K" >&2; exit 2 ;; esac
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
while read -r cls id tile _; do
  [[ -z "${cls:-}" || "$cls" == \#* ]] && continue
  dir="Scans/$cls"
  if [[ -z "${id:-}" ]]; then
    echo "$cls: id не задан, процедурная плитка"
    continue
  fi
  if [[ ! "$id" =~ ^[A-Za-z0-9_]+$ ]]; then
    echo "$cls: странный id «$id», пропускаю" >&2
    continue
  fi
  zip="$tmp/${id}_${res}-JPG.zip"
  echo "$cls: $id ($res)"
  curl -fsSL --retry 3 -o "$zip" "https://ambientcg.com/get?file=${id}_${res}-JPG.zip"
  rm -rf "$dir"
  mkdir -p "$dir"
  # нужны только цвет, нормаль (OpenGL) и шероховатость
  unzip -q -j -o "$zip" '*_Color.jpg' '*_NormalGL.jpg' '*_Roughness.jpg' -d "$dir" || true
  if ! ls "$dir"/*_Color.jpg >/dev/null 2>&1 || ! ls "$dir"/*_NormalGL.jpg >/dev/null 2>&1; then
    echo "$cls: в архиве нет Color или NormalGL" >&2
    rm -rf "$dir"
    continue
  fi
  echo "${tile:-2}" > "$dir/tile.txt"
  printf 'ambientCG %s, CC0 1.0 (https://ambientcg.com/view?id=%s)\n' "$id" "$id" > "$dir/SOURCE.txt"
done < tools/scans.txt
