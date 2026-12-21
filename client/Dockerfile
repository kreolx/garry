FROM node:22-alpine AS build
WORKDIR /app

COPY package.json package-lock.json ./
COPY client/package.json client/
RUN npm ci --no-audit --no-fund --maxsockets=2 --fetch-retries=5 --fetch-retry-mintimeout=2000 --fetch-retry-maxtimeout=20000 --fetch-timeout=120000

COPY shared/proto shared/proto
COPY scripts scripts
COPY client client
ARG VITE_CDN_URL=
ENV VITE_CDN_URL=${VITE_CDN_URL}
RUN npm run build --workspace client

FROM nginx:1.27-alpine AS runtime
COPY client/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/client/dist /usr/share/nginx/html
EXPOSE 80
