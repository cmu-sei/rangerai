# Scenario Builder UI. Build from the repository root:
#   docker build -f src/scenario-builder/ui/Dockerfile .
# The UI bundles the agent (../agent's browser build), so both are installed and built here.
FROM node:24-alpine AS build
WORKDIR /src/scenario-builder
COPY src/scenario-builder/agent/package.json src/scenario-builder/agent/package-lock.json agent/
RUN cd agent && npm ci
COPY src/scenario-builder/ui/package.json src/scenario-builder/ui/package-lock.json ui/
RUN cd ui && npm ci
COPY src/scenario-builder/agent/ agent/
COPY src/scenario-builder/ui/ ui/
# prebuild (scripts/agent-web.mjs) builds the agent's bundle first
RUN cd ui && npm run build -- --configuration production

FROM nginxinc/nginx-unprivileged:stable-alpine AS prod
COPY src/scenario-builder/ui/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /src/scenario-builder/ui/dist/ui/browser /usr/share/nginx/html
# APP_BASEHREF (e.g. /scenario-builder) puts the UI under a path when the container starts. nginx runs as an
# unprivileged user, so the script needs to be able to rewrite index.html and add the link.
COPY --chmod=755 src/scenario-builder/ui/nginx-basehref.sh /docker-entrypoint.d/40-basehref.sh
USER root
RUN chown -R 101:0 /usr/share/nginx/html && chmod -R g+w /usr/share/nginx/html
USER 101
ENV APP_BASEHREF=""
EXPOSE 8080
