# syntax=docker/dockerfile:1

FROM node:22-bookworm-slim AS build
WORKDIR /app/load-tests

COPY load-tests/package.json load-tests/package-lock.json ./
RUN npm ci --ignore-scripts --no-audit --no-fund

# generate-proto.mjs resolves both protoc and protoc-gen-ts from this
# load-tests-local installation; no repository-root npm install is needed.
COPY shared/proto /app/shared/proto
COPY load-tests/tsconfig.json ./tsconfig.json
COPY load-tests/scripts ./scripts
COPY load-tests/src ./src
RUN npm run build \
    && npm prune --omit=dev --ignore-scripts \
    && mkdir -p /var/lib/bot-host

FROM gcr.io/distroless/nodejs22-debian12:nonroot AS runtime
WORKDIR /app/load-tests
ENV NODE_ENV=production

COPY --from=build --chown=65532:65532 /app/load-tests/package.json ./package.json
COPY --from=build --chown=65532:65532 /app/load-tests/node_modules ./node_modules
COPY --from=build --chown=65532:65532 /app/load-tests/dist ./dist
# An empty, writable mount point only. Credentials and learning JSON are
# supplied at runtime and are never copied into an image layer.
COPY --from=build --chown=65532:65532 /var/lib/bot-host /var/lib/bot-host

USER 65532:65532
STOPSIGNAL SIGTERM
ENTRYPOINT ["/nodejs/bin/node", "dist/resident-cli.js"]
CMD ["--auth", "password"]
