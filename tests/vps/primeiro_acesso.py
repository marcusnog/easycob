"""Regressão com PostgreSQL real. Recebe pelo stdin o access token de um usuário novo."""
import json
import sys
from concurrent.futures import ThreadPoolExecutor
from threading import Barrier
from urllib.request import Request, urlopen


def verificar_primeiro_acesso(base, token):
    barreira = Barrier(8)

    def consultar(_):
        requisicao = Request(base.rstrip("/") + "/tenant/me", headers={
            "Host": "api", "Authorization": "Bearer " + token})
        barreira.wait(timeout=15)
        with urlopen(requisicao, timeout=30) as resposta:
            assert resposta.status == 200
            return json.load(resposta)["id"]

    with ThreadPoolExecutor(max_workers=8) as pool:
        usuarios = set(pool.map(consultar, range(8)))
    assert len(usuarios) == 1, "As requisições retornaram usuários diferentes"
    print("Oito requisições simultâneas retornaram o mesmo usuário.")


if __name__ == "__main__":
    verificar_primeiro_acesso(sys.argv[1], sys.stdin.readline().strip())
