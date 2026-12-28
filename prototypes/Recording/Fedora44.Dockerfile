# Use a local Fedora 44 base imported from the verified x86_64 OCI archive.
FROM flypin-f44base:local AS desktop
ARG FEDORA_BASEURL=https://dl.fedoraproject.org/pub/fedora/linux/releases/44/Everything/x86_64/os/
RUN dnf -y --repo=fedora --setopt=fedora.metalink= --setopt=fedora.baseurl="$FEDORA_BASEURL" \
    --setopt=fedora.gpgcheck=1 --setopt=install_weak_deps=False --setopt=max_parallel_downloads=8 \
    install python3 xorg-x11-server-Xvfb xorg-x11-xauth xdotool dbus-daemon libicu fontconfig \
    libX11 libXrandr libXi libXcursor libSM libICE libXtst libXext libXrender libXfixes libxcb \
    libX11-xcb dejavu-sans-fonts && useradd -m tester
USER tester

FROM desktop AS audio
ARG FEDORA_BASEURL=https://dl.fedoraproject.org/pub/fedora/linux/releases/44/Everything/x86_64/os/
USER root
RUN dnf -y --repo=fedora --setopt=fedora.metalink= --setopt=fedora.baseurl="$FEDORA_BASEURL" \
    --setopt=fedora.gpgcheck=1 --setopt=install_weak_deps=False --setopt=max_parallel_downloads=8 \
    install pipewire pipewire-pulseaudio wireplumber pulseaudio-utils
USER tester
