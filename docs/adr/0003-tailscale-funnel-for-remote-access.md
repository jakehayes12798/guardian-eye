# Tailscale Funnel for remote/phone reachability

GuardianEye needs to be reachable from Jake's phone, but it carries financial and
health credentials, so "public but obscure" isn't good enough on its own. Tailscale
Funnel exposes just the Gateway's one endpoint publicly over HTTPS with no open
router ports, which the Gateway's own bearer-token auth (ADR-0002) then actually
protects — Funnel itself provides no access control of its own ("whoever has the URL
can reach it"), so the Gateway's auth is load-bearing here, not optional.

Considered: Cloudflare Tunnel + Cloudflare Access (rejected — more moving parts, and
Access would be a second auth system layered on top of the Gateway's own); raw
port-forwarding plus a reverse proxy (rejected outright given the sensitivity of
what's exposed).
