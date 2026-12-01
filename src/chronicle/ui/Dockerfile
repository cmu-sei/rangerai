# Chronicle UI. Build from the repository root:
#   docker build -f src/chronicle/ui/Dockerfile .
FROM node:24-alpine AS build
WORKDIR /src/chronicle/ui
COPY src/chronicle/ui/package.json src/chronicle/ui/package-lock.json ./
RUN npm ci
COPY src/chronicle/ui/ ./
RUN npx ng build --configuration production

FROM nginxinc/nginx-unprivileged:stable-alpine AS prod
COPY src/chronicle/ui/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /src/chronicle/ui/dist/ui/browser /usr/share/nginx/html
EXPOSE 8080
