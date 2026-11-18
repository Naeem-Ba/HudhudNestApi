# Hudhud AI inference host (Stage 1, step B11)

**Status: written, never executed.** Nothing here runs until the owner has picked the model (evaluation, doc 18)
and bought a server (decision D3). The API keeps answering with the rule-based understanding until then.

## What it is

One stateless Linux machine in Germany that runs a self-hosted open-weight model with llama.cpp's `llama-server`,
behind Caddy for TLS. It holds no database, no user data and no message logs; it can be rebuilt from this folder
in minutes, so it needs no backup.

```
Render API ──HTTPS + bearer key──▶ Caddy :443 ──▶ llama-server 127.0.0.1:8080
             (only /health and /v1/chat/completions are forwarded; everything else is 404)
```

The API sends only the user's message and a fixed instruction; never a user id, contact details, listings or history.

## Files

| File | Purpose |
|---|---|
| `setup.sh` | Idempotent installer for Ubuntu 24.04: updates, firewall (22/80/443), keys-only SSH, llama.cpp build at a pinned tag, model download checked by SHA-256, generated API key, systemd service, Caddy. |
| `llama-server.service` | Runs the model as an unprivileged user on loopback, with message logging off. |
| `Caddyfile.template` | TLS and the two allowed paths; request bodies capped at 64 KB; the Authorization header is dropped from access logs. |

## Steps (owner, after the evaluation and the purchase)

1. Buy the server chosen in D3 (doc 17: CPU EX44/EX63/CCX33 or GPU GEX44). Add your SSH key when ordering.
2. Point a DNS A record (e.g. `ai.<your domain>`) to the server's address.
3. Copy this folder to the server and run, as root:
   ```
   AI_DOMAIN=ai.example.org MODEL_URL=<from the evaluation report> MODEL_SHA256=<from the report> \
   LLAMA_CPP_TAG=<from the report> bash setup.sh
   ```
4. Read the generated key: `sudo cat /etc/hudhud-ai/api-key`.
5. On Render (API service, Environment), set:
   - `HudhudAi__ModelProvider=OpenAiCompatible`
   - `HudhudAi__Model__BaseUrl=https://ai.example.org`
   - `HudhudAi__Model__ApiKey=<the key>` (secret)
   - `HudhudAi__Model__MaxConcurrency=<PARALLEL, default 2>`
   - `HudhudAi__ModelMode=WhenUnclear` first (the model only sees messages the rules cannot read); `Primary` later,
     if the evaluation shows the model is better on every group.
6. Redeploy. The log line "Hudhud AI model host is healthy" confirms the connection; metrics
   `hudhudnest_ai_intents_total{source}` and `hudhudnest_ai_model_calls_total{outcome}` show it working.

## Turning it off

- Instantly: `HudhudAi__ModelMode=Off` (or `HudhudAi__ModelProvider=None`) on Render. The assistant keeps working with rules.
- The server can then be cancelled; nothing else depends on it.

## Guarantees in the API code

- Only one provider exists and it refuses hosted AI services (OpenAI, Anthropic, Google, Mistral, OpenRouter, Azure,
  Hugging Face inference, …) at start-up; there is no fallback to any paid service.
- Remote hosts need `https` and a key; plain `http` is accepted only for a model on the same machine.
- The model's answer must match a fixed JSON schema; places and wishes must be words from the message; every value is
  validated again before a search. A timeout, a full queue or a bad answer falls back to the rules.
