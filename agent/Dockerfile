# Python 的服务。在仓库根目录运行：docker build -f agent/Dockerfile .
FROM python:3.14-slim
LABEL org.opencontainers.image.source=https://github.com/albertdong2020/food-label-agent
WORKDIR /app
COPY agent/requirements.txt .
# pytest 只在本机用，不装进镜像
RUN grep -v '^pytest' requirements.txt > runtime.txt && pip install --no-cache-dir -r runtime.txt
COPY agent/food_label_agent ./food_label_agent
# 进度放容器自己的磁盘，不放 /home：那是网络共享盘，SQLite 会锁住
ENV AGENT_DATA=/tmp/service.db PYTHONUNBUFFERED=1
# 不用 root 运行
RUN useradd --system app
USER app
CMD ["python", "-m", "food_label_agent.service"]
