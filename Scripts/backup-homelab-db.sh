#!/usr/bin/env bash
# Respaldo de las bases del homelab (credit, crm) con pg_dump formato custom.
# Lee las credenciales de Docs/credentials.json (postgres.homelab). No las imprime.
# Uso: Scripts/backup-homelab-db.sh [directorio_destino]
# Variables: CREDENTIALS_FILE (default Docs/credentials.json), BACKUP_DIR (default ~/Backups/credit-homelab), KEEP_DAYS (default 14), DBS (default "credit crm")
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PATH="/usr/local/opt/libpq/bin:/opt/homebrew/opt/libpq/bin:$PATH"
BACKUP_DIR="${1:-${BACKUP_DIR:-$HOME/Backups/credit-homelab}}"
KEEP_DAYS="${KEEP_DAYS:-14}"
DBS="${DBS:-credit crm}"
STAMP="$(date +%Y%m%d-%H%M%S)"

command -v pg_dump >/dev/null || { echo "pg_dump no encontrado (libpq)"; exit 1; }
CREDS="${CREDENTIALS_FILE:-$ROOT/Docs/credentials.json}"
read -r PGHOST PGUSER PGPASSWORD < <(python3 -I - "$CREDS" <<'PY'
import json,sys
h=json.load(open(sys.argv[1]))["postgres"]["homelab"]
print(h["host"],h["user"],h["password"])
PY
)
export PGHOST PGUSER PGPASSWORD PGPORT="${PGPORT:-5432}" PGCONNECT_TIMEOUT=15

mkdir -p "$BACKUP_DIR"; chmod 700 "$BACKUP_DIR"
fail=0
for db in $DBS; do
  out="$BACKUP_DIR/${db}-${STAMP}.dump"
  if pg_dump -Fc --no-owner -d "$db" -f "$out.partial" \
     && pg_restore --list "$out.partial" >/dev/null; then
    mv "$out.partial" "$out"
    echo "OK  $db -> $out ($(du -h "$out" | cut -f1))"
  else
    rm -f "$out.partial"; echo "FALLO $db" >&2; fail=1
  fi
done
# Retención: borra respaldos con más de KEEP_DAYS días, pero siempre conserva los 3 más recientes por base.
for db in $DBS; do
  ls -1t "$BACKUP_DIR/${db}-"*.dump 2>/dev/null | tail -n +4 | while read -r f; do
    find "$f" -mtime +"$KEEP_DAYS" -delete
  done
done
exit $fail
