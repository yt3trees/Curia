#!/bin/bash
# macOS で Curia.app を作り、dist/ に zip を出す。
#   使い方: Mac/Packaging/build-app.sh [osx-arm64|osx-x64]   (省略時はこの Mac の種類)
#
# 環境変数 (どれもなければ ad-hoc 署名で、公証はしない)
#   CURIA_SIGN_IDENTITY   "Developer ID Application: 名前 (TEAMID)"
#   CURIA_NOTARY_PROFILE  notarytool store-credentials で保存したプロファイル名
#   APPLE_ID, APPLE_TEAM_ID, APPLE_APP_PASSWORD   プロファイルの代わりに直接指定する場合
set -euo pipefail

if [[ "$(uname -s)" != "Darwin" ]]; then
  echo "This script must run on macOS." >&2
  exit 1
fi

case "${1:-$(uname -m)}" in
  osx-arm64 | arm64) rid=osx-arm64 ;;
  osx-x64 | x86_64) rid=osx-x64 ;;
  *) echo "Usage: $0 [osx-arm64|osx-x64]" >&2; exit 2 ;;
esac

packaging="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$packaging/../.." && pwd)"
project="$root/Mac/Curia.Mac.csproj"
work="$root/dist/$rid"
app="$work/Curia.app"
zip="$root/dist/Curia-$rid.zip"
executable=Curia.Mac
identity="${CURIA_SIGN_IDENTITY:--}"

rm -rf "$work" "$zip"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"

# ---------- publish ----------
dotnet publish "$project" -c Release -r "$rid" --self-contained true \
  -p:UseAppHost=true -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false \
  -o "$work/publish"
cp -R "$work/publish/." "$app/Contents/MacOS/"
chmod +x "$app/Contents/MacOS/$executable"

# ---------- Info.plist ----------
version="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$project" | head -n 1)"
[[ -n "$version" ]] || { echo "Version not found in $project" >&2; exit 1; }
cp "$packaging/Info.plist" "$app/Contents/Info.plist"
/usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $version" \
  -c "Set :CFBundleVersion $version" "$app/Contents/Info.plist"
plutil -lint "$app/Contents/Info.plist"

# ---------- アイコン ----------
ico="$root/Assets/app.ico"
# ICO の目次から、little endian の整数を読む
read_le() {
  od -A n -t u1 -j "$1" -N "$2" "$ico" | awk '{ for (i = 1; i <= NF; i++) a[++n] = $i } END { v = 0; for (i = n; i >= 1; i--) v = v * 256 + a[i]; print v }'
}
# 一番大きい画像 (PNG で入っている) を取り出す
count="$(read_le 4 2)"
best=0
size=0
offset=0
for ((i = 0; i < count; i++)); do
  entry=$((6 + i * 16))
  width="$(read_le "$entry" 1)"
  if ((width == 0)); then width=256; fi
  if ((width > best)); then
    best=$width
    size="$(read_le $((entry + 8)) 4)"
    offset="$(read_le $((entry + 12)) 4)"
  fi
done
dd if="$ico" of="$work/icon.png" bs=1 skip="$offset" count="$size" 2>/dev/null

iconset="$work/Curia.iconset"
mkdir -p "$iconset"
for points in 16 32 128 256; do
  sips -z "$points" "$points" "$work/icon.png" --out "$iconset/icon_${points}x${points}.png" >/dev/null
  # 元の画像より大きくはしない
  if ((points * 2 <= best)); then
    sips -z $((points * 2)) $((points * 2)) "$work/icon.png" --out "$iconset/icon_${points}x${points}@2x.png" >/dev/null
  fi
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/Curia.icns"

# ---------- 署名 ----------
# ad-hoc でも hardened runtime を有効にし、entitlements の不足を公証の前に見つける
if [[ "$identity" == "-" ]]; then timestamp=--timestamp=none; else timestamp=--timestamp; fi
sign() { codesign --force --options runtime "$timestamp" --sign "$identity" "$@"; }

# 同梱ファイルの時刻が未来だと codesign が timestamps differ で失敗するため、署名前に揃える
find "$app" -exec touch {} +

# 中のファイルから先に署名し、最後にバンドル全体に署名する (--deep は使わない)
find "$app/Contents/MacOS" -type f ! -path "$app/Contents/MacOS/$executable" -print0 |
  while IFS= read -r -d '' file; do
    # .NET 10.0.16 の libclrgc.dylib は、付いてくる署名の時刻が 182 秒ずれていて、上書きの署名が失敗する。
    # 元の署名を外してから署名する (署名のないファイルでは失敗するので、結果は見ない)
    codesign --remove-signature "$file" 2>/dev/null || true
    sign "$file"
  done
sign --entitlements "$packaging/entitlements.plist" "$app"
codesign --verify --deep --strict --verbose=2 "$app"

# ---------- zip と公証 ----------
# ditto は、Mach-O 以外のファイルの署名 (拡張属性) も残す
make_zip() { rm -f "$zip"; ditto -c -k --sequesterRsrc --keepParent "$app" "$zip"; }
make_zip

if [[ "$identity" != "-" ]]; then
  notary=()
  if [[ -n "${CURIA_NOTARY_PROFILE:-}" ]]; then
    notary=(--keychain-profile "$CURIA_NOTARY_PROFILE")
  elif [[ -n "${APPLE_ID:-}" && -n "${APPLE_TEAM_ID:-}" && -n "${APPLE_APP_PASSWORD:-}" ]]; then
    notary=(--apple-id "$APPLE_ID" --team-id "$APPLE_TEAM_ID" --password "$APPLE_APP_PASSWORD")
  fi
  if ((${#notary[@]} > 0)); then
    xcrun notarytool submit "$zip" "${notary[@]}" --wait
    # 却下されると staple が失敗し、ここで止まる (理由は xcrun notarytool log で見る)
    xcrun stapler staple "$app"
    xcrun stapler validate "$app"
    make_zip
  else
    echo "Notarization skipped: no notary credentials." >&2
  fi
fi

echo "App: $app"
echo "Zip: $zip"
