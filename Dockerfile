FROM debian:bookworm-slim AS build
RUN apt-get update && apt-get install -y --no-install-recommends gcc libc6-dev && rm -rf /var/lib/apt/lists/*
COPY linux/omv_server.c /src/omv_server.c
RUN gcc -O2 -std=c11 -Wall -Wextra /src/omv_server.c -o /src/omv_server -pthread

FROM debian:bookworm-slim
RUN apt-get update && apt-get install -y --no-install-recommends curl ca-certificates && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY . /app
COPY --from=build /src/omv_server /app/omv_server
RUN chmod +x /app/omv_server
ENV PORT=8080 OMV_HOST=0.0.0.0 OMV_PUBLIC_DIR=/app OMV_FILES_DIR=/app OMV_CORS_ORIGIN=* OMV_RATE_LIMIT=120 OMV_ALLOW_PROXY=0
EXPOSE 8080
CMD ["/app/omv_server"]