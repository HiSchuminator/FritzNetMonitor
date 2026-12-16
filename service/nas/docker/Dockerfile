# Nur nötig, wenn Sie ein eigenes Image bauen möchten (docker build -t fritznetmonitor .).
# Normalerweise reicht docker-compose.yml, die ohne Bauen auskommt.
FROM mcr.microsoft.com/dotnet/runtime-deps:8.0
COPY app/fritznetmonitor-service /app/fritznetmonitor-service
RUN chmod +x /app/fritznetmonitor-service
WORKDIR /data
ENV FNM_CONFIG=/data/config.json
EXPOSE 8484
ENTRYPOINT ["/app/fritznetmonitor-service"]
