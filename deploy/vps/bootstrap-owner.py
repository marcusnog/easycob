"""Provisiona um Owner e sua empresa na VPS. Executar em /opt/easycob como root."""
import argparse
import json
import os
from pathlib import Path
import re
import secrets
import subprocess
import uuid

import requests


def provisionar(login, empresa):
    if not re.fullmatch(r"[a-z][a-z0-9-]{2,39}", login):
        raise ValueError("Login fora do formato permitido")
    env = dict(linha.split("=", 1) for linha in Path(".env").read_text().splitlines()
               if linha.strip() and not linha.startswith("#"))
    base = f"http://{env['INGRESS_IP']}:8180"
    http = requests.Session()
    resposta = http.post(f"{base}/realms/master/protocol/openid-connect/token", data={
        "grant_type": "password", "client_id": "admin-cli",
        "username": "infra-admin", "password": env["KC_ADMIN_PASSWORD"],
    }, timeout=15)
    resposta.raise_for_status()
    http.headers["Authorization"] = "Bearer " + resposta.json()["access_token"]
    admin = base + "/admin/realms/easycob"

    def chamada(metodo, recurso, **dados):
        r = http.request(metodo, admin + recurso, timeout=15, **dados)
        r.raise_for_status()
        return r

    perfil = chamada("GET", "/users/profile").json()
    if not any(a["name"] == "tenant_id" for a in perfil["attributes"]):
        perfil["attributes"].append({"name": "tenant_id", "permissions": {
            "view": ["admin"], "edit": ["admin"]}, "multivalued": False})
        chamada("PUT", "/users/profile", json=perfil)

    os.umask(0o077)
    arquivo = Path(f"primeiro-acesso-{login}.json")
    existentes = chamada("GET", "/users", params={"username": login, "exact": "true"}).json()
    if existentes:
        raise SystemExit("Login existente. As credenciais atuais foram preservadas.")
    if arquivo.exists():
        dados = json.loads(arquivo.read_text())
    else:
        dados = {"login": login, "tenant_id": str(uuid.uuid4()), "senha": secrets.token_urlsafe(24)}
        with arquivo.open("x") as f:
            json.dump(dados, f)
    subprocess.run(["docker", "compose", "exec", "-T", "postgres", "psql", "-U", "postgres",
                    "-d", "easycob", "-v", "ON_ERROR_STOP=1", "-v", "tenant=" + dados["tenant_id"],
                    "-v", "empresa=" + empresa], input=(
                        "INSERT INTO tenants (id,name,time_zone,currency,created_at) "
                        "VALUES (:'tenant',:'empresa','America/Sao_Paulo','BRL',now()) "
                        "ON CONFLICT (id) DO NOTHING;"), text=True, check=True)
    chamada("POST", "/users", json={
        "username": login, "firstName": empresa, "lastName": "EasyCob", "enabled": True,
        "email": f"{login}@easycob.invalid", "attributes": {"tenant_id": [dados["tenant_id"]]},
        "groups": ["/Owner"], "credentials": [{"type": "password", "value": dados["senha"],
                                              "temporary": True}],
    })
    print(f"Primeiro acesso disponível em {arquivo.resolve()}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("login")
    parser.add_argument("empresa")
    args = parser.parse_args()
    provisionar(args.login, args.empresa)
