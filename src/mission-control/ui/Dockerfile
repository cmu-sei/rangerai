# Mission Control UI. Build from the repository root:
#   docker build -f src/mission-control/ui/Dockerfile .
# The UI bundles the agent (../agent's browser build), so both are installed and built here.
FROM node:24-alpine AS build
WORKDIR /src/mission-control
COPY src/mission-control/agent/package.json src/mission-control/agent/package-lock.json agent/
RUN cd agent && npm ci
COPY src/mission-control/ui/package.json src/mission-control/ui/package-lock.json ui/
RUN cd ui && npm ci
COPY src/mission-control/agent/ agent/
COPY src/mission-control/ui/ ui/
# prebuild (scripts/agent-web.mjs) builds the agent's bundle first
RUN cd ui && npm run build -- --configuration production

FROM nginxinc/nginx-unprivileged:stable-alpine AS prod
COPY src/mission-control/ui/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /src/mission-control/ui/dist/ui/browser /usr/share/nginx/html
# APP_BASEHREF (e.g. /mission-control) puts the UI under a path when the container starts. nginx runs as an
# unprivileged user, so the script needs to be able to rewrite index.html and add the link.
COPY --chmod=755 src/mission-control/ui/nginx-basehref.sh /docker-entrypoint.d/40-basehref.sh
# The commit this image is built from, as build.json beside index.html: the footer shows it as the UI's build.
ARG COMMIT=""
USER root
RUN printf '{"commit":"%.7s"}\n' "$COMMIT" > /usr/share/nginx/html/build.json \
    && chown -R 101:0 /usr/share/nginx/html && chmod -R g+w /usr/share/nginx/html
USER 101
ENV APP_BASEHREF=""
EXPOSE 8080
