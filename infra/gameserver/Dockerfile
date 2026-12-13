# Runtime image for the headless Unity Linux Dedicated Server build (Phase 1).
#
# The build itself is NOT in the image: docker-compose.yml bind-mounts
# infra/gameserver/builds/current (written by scripts/deploy-gameserver.ps1) read-only at
# /srv/gameserver/current. A new deploy therefore needs no image rebuild, only a recreate
# (gameserver-release.sh does that). Rebuild the image only when this folder changes:
#   docker compose build gameserver-1
#
# The same image runs the server (command "server", service gameserver-1) and the headless
# bot clients (command "bots", service "bots", compose profile "bots").

FROM ubuntu:24.04

# ca-certificates: outgoing HTTPS (API calls from Phase 5).
# iproute2: "ss" for the healthcheck and "tc qdisc ... netem" for latency/loss tests
# (the service has cap_add NET_ADMIN; run tc as root: docker compose exec -u root ...).
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates iproute2 \
    && rm -rf /var/lib/apt/lists/*

# Non-root user. Unity writes its config/crash files under $HOME/.config/unity3d.
RUN useradd --system --uid 10001 --user-group --create-home --home-dir /home/gameserver \
        --shell /usr/sbin/nologin gameserver

# --chmod: the scripts work even if the executable bit got lost on a Windows clone.
COPY --chmod=0755 entrypoint.sh /usr/local/bin/gameserver-entrypoint
COPY --chmod=0755 run-bots.sh /usr/local/bin/run-bots

ENV GAMESERVER_DIR=/srv/gameserver/current \
    GAMESERVER_EXECUTABLE=GameServer.x86_64

USER gameserver
WORKDIR /home/gameserver

ENTRYPOINT ["/usr/local/bin/gameserver-entrypoint"]
CMD ["server"]
