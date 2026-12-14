#!/bin/sh
# DO-162 (865de865, a4bcc866): repo-sync для Board-пилота с проверяемой меткой
# последнего успешного внешнего fetch. Метка обновляется ТОЛЬКО после git fetch
# rc=0, успешной проверки нужного ref и успешной записи+rename файла метки.
# Локальный опрос Board её не обновляет. Credentials не использует.
set -u

REPO="${REPO:-/git/chat.git}"
REMOTE="${REMOTE:-origin}"
BRANCH="${BRANCH:-pilot/board-chat-shadow-candidate}"
SIGNAL="${SIGNAL:-$REPO/.last-fetch-ok}"
INTERVAL="${INTERVAL:-60}"

while true; do
  if ! git -C "$REPO" fetch --prune "$REMOTE" "+refs/heads/*:refs/heads/*"; then
    echo "repo-sync: git fetch failed at $(date -u +%FT%TZ); signal NOT updated" >&2
  else
    sha="$(git -C "$REPO" rev-parse --verify "refs/heads/$BRANCH^{commit}" 2>/dev/null || true)"
    if [ -z "$sha" ]; then
      echo "repo-sync: fetch rc=0 but ref refs/heads/$BRANCH not found at $(date -u +%FT%TZ); signal NOT updated" >&2
    else
      ts="$(date -u +%FT%TZ)"
      tmp="${SIGNAL}.tmp.$$"
      if printf '%s ref=%s sha=%s fetch_rc=0\n' "$ts" "$BRANCH" "$sha" > "$tmp" && mv "$tmp" "$SIGNAL"; then
        :
      else
        rm -f "$tmp" 2>/dev/null || true
        echo "repo-sync: signal write/rename failed for $SIGNAL at $(date -u +%FT%TZ); signal NOT updated" >&2
      fi
    fi
  fi
  sleep "$INTERVAL"
done
