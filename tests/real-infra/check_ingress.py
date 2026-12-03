"""Verifica a estrutura do ingress; não substitui execução no Traefik."""
from pathlib import Path

import yaml

documents = list(yaml.safe_load_all(Path("deploy/vps/ingress.yaml.in").read_text(encoding="utf-8")))
resources = {(item["kind"], item["metadata"]["name"]): item for item in documents}
ingress = resources[("Ingress", "webhook")]
assert ingress["spec"]["tls"][0]["hosts"] == ["${PUBLIC_HOST}"]
path = ingress["spec"]["rules"][0]["http"]["paths"][0]
assert path["path"] == "/webhooks/whatsapp" and path["pathType"] == "Exact"
assert path["backend"]["service"]["name"] == "api"
annotations = ingress["metadata"]["annotations"]
assert "websecure" in annotations["traefik.ingress.kubernetes.io/router.entrypoints"]
assert "easycob-webhook-limit@kubernetescrd" in annotations["traefik.ingress.kubernetes.io/router.middlewares"]
assert resources[("Middleware", "webhook-limit")]["spec"]["rateLimit"] == {"average": 2, "burst": 20}
assert resources[("Middleware", "webhook-host")]["spec"]["headers"]["customRequestHeaders"]["Host"] == "api"
print("Estrutura do ingress HTTPS e do limite validada; Traefik não executado.")
