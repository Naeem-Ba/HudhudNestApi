# Alertmanager for the Render deployment. Render "Web Service" (Docker), Free plan. Without it Prometheus evaluates
# the alert rules and tells nobody (QA Phase 21, P21-D01). Build context is the repository root.
FROM prom/alertmanager:v0.34.2

COPY observability/alertmanager/render-config.sh /render-config.sh
COPY observability/render/alertmanager/docker-entrypoint.sh /docker-entrypoint.sh

USER root
RUN chmod +x /render-config.sh /docker-entrypoint.sh
USER nobody

ENTRYPOINT ["/docker-entrypoint.sh"]
