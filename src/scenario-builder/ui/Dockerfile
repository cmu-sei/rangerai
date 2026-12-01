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
EXPOSE 8080
