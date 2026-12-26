# 在仓库根目录运行：docker build -f probe/agent/Dockerfile .
FROM python:3.14-slim
LABEL org.opencontainers.image.source=https://github.com/albertdong2020/food-label-agent
WORKDIR /app
COPY agent/requirements.txt .
# pytest 只在本机用，不装进镜像。starlette 和 uvicorn 是 mcp 带来的。
RUN grep -v '^pytest' requirements.txt > runtime.txt && pip install --no-cache-dir -r runtime.txt
COPY agent/food_label_agent ./food_label_agent
COPY probe/agent/main.py .
# 不用 root 运行
RUN useradd --system app
USER app
CMD ["python", "main.py"]
