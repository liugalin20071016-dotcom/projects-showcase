FROM python:3.12-slim
ENV PYTHONDONTWRITEBYTECODE=1 PYTHONUNBUFFERED=1
WORKDIR /app
COPY hub /app/hub
COPY config /app/config
COPY docs /app/docs
COPY web /app/web
RUN mkdir -p /app/data /app/workspaces
EXPOSE 8787
CMD ["python", "-m", "hub.server", "--root", "/app"]
