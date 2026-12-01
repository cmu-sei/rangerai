#!/bin/sh
# Serves the UI under APP_BASEHREF (e.g. /chronicle): rewrites <base href> and links the files under the prefix, as
# Player's nginx-basehref.sh does. Run by the nginx image's entrypoint at each start; safe to run again on a restart.
set -e

src=/usr/share/nginx/html
basehref=$(echo "$APP_BASEHREF" | sed -e 's,^/*,,' -e 's,/*$,,')
if [ -n "$basehref" ]; then
  sed -i "s,<base href=\"[^\"]*\">,<base href=\"/$basehref/\">," "$src/index.html"
  dst=$src/$basehref
  if [ ! -e "$dst" ]; then
    mkdir -p "$(dirname "$dst")"
    ln -s "$src" "$dst"
  fi
fi
