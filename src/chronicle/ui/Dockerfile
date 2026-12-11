# Chronicle UI. Build from the repository root:
#   docker build -f src/chronicle/ui/Dockerfile .
# Run under a path with APP_BASEHREF, e.g. -e APP_BASEHREF=/chronicle.
FROM node:24-alpine AS build
WORKDIR /src/chronicle/ui
COPY src/chronicle/ui/package.json src/chronicle/ui/package-lock.json ./
RUN npm ci
COPY src/chronicle/ui/ ./
# prebuild checks no address skips <base href>
RUN npm run build -- --configuration production

FROM nginxinc/nginx-unprivileged:stable-alpine AS prod
COPY src/chronicle/ui/nginx.conf /etc/nginx/conf.d/default.conf
COPY src/chronicle/ui/nginx-basehref.sh /docker-entrypoint.d/40-basehref.sh
COPY --from=build /src/chronicle/ui/dist/ui/browser /usr/share/nginx/html
# The entrypoint rewrites index.html and links the files under APP_BASEHREF as the unprivileged user (or any user in
# group 0, as OpenShift runs it), so that user may write there.
# The commit this image is built from, as build.json beside index.html: the footer shows it as the UI's build.
ARG COMMIT=""
USER root
RUN chmod 755 /docker-entrypoint.d/40-basehref.sh \
    && printf '{"commit":"%.7s"}\n' "$COMMIT" > /usr/share/nginx/html/build.json \
    && chown -R 101:0 /usr/share/nginx/html && chmod -R g+w /usr/share/nginx/html
USER 101
ENV APP_BASEHREF=""
EXPOSE 8080
