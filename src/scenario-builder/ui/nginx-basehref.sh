#!/bin/sh
# Serves the UI under APP_BASEHREF (e.g. /scenario-builder), as Player's image does: <base href> is rewritten in
# index.html, and the files are linked under the prefix so nginx finds /scenario-builder/main-*.js. Empty, the UI is
# at /. Runs from /docker-entrypoint.d/ at every container start, so it must be safe to run twice.
set -e

src=/usr/share/nginx/html
basehref=$(echo "$APP_BASEHREF" | sed -e 's,^/*,,' -e 's,/*$,,')
if [ -n "$basehref" ]; then
  sed -i "s,<base href=\"[^\"]*\",<base href=\"/$basehref/\"," $src/index.html
  dst=$src/$basehref
  if [ ! -e "$dst" ]; then
    mkdir -p "$(dirname "$dst")"
    ln -s $src "$dst"
  fi
fi
