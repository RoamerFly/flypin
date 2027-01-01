FROM ubuntu:24.04
RUN apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
    xauth xvfb dbus-daemon openbox xdotool x11-utils xclip python3 python3-pil \
    libfontconfig1 libice6 libsm6 libxrandr2 libxi6 libxcursor1 libxcomposite1 libxmu6 \
    libxtst6 libxkbcommon0 libgl1-mesa-dri libicu74 fonts-noto-cjk fonts-dejavu-core \
    && useradd -m -u 15531 -s /bin/bash flypintest
COPY linux_fresh_ocr.py /probe.py
COPY baseline.png ruled.png /samples/
USER flypintest
WORKDIR /home/flypintest
ENV LANG=C.UTF-8 XDG_SESSION_TYPE=x11
ENTRYPOINT ["xvfb-run","-a","-s","-screen 0 1440x900x24 -dpi 96 -noreset -nolisten tcp","dbus-run-session","--","python3","-IBu","/probe.py"]
