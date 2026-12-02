#!/usr/bin/env bash
# Deja la base `credit` del homelab lista para probar desde cero: respalda y borra eventos, streams,
# snapshots, outbox, checkpoints, fallos, auditoría, idempotencia y todas las proyecciones rm_*.
# Conserva catálogos (productos, políticas, tasas), clientes, perfiles, socios y suscripciones de webhooks.
# La fecha contable se reabre sola con la fecha de hoy (su stream se borra).
# Uso: Scripts/reset-homelab-test-data.sh --yes
set -euo pipefail

[[ "${1:-}" == "--yes" ]] || { echo "Borra datos de la base credit. Repite con --yes para confirmar."; exit 1; }

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PATH="/usr/local/opt/libpq/bin:/opt/homebrew/opt/libpq/bin:$PATH"
CREDS="${CREDENTIALS_FILE:-$ROOT/Docs/credentials.json}"

eval "$(python3 -I - "$CREDS" <<'PY'
import json,sys
h=json.load(open(sys.argv[1]))["postgres"]["homelab"]
print(f"export PGHOST='{h['host']}' PGUSER='{h['user']}' PGPASSWORD='{h['password']}' PGDATABASE=credit")
PY
)"

echo "== Respaldo previo =="
DBS=credit "$ROOT/Scripts/backup-homelab-db.sh"

echo "== Limpieza =="
psql -v ON_ERROR_STOP=1 <<'SQL'
begin;
truncate table
  event_outbox, stored_events, event_streams, event_snapshots,
  projection_checkpoints, projection_failures, audit_log, idempotency_keys,
  rm_customer_loans, rm_delinquent_loans, rm_loan_installments, rm_loan_portfolio, rm_loan_summaries,
  rm_payment_history, rm_payment_tracking, rm_pending_disbursements, rm_restructure_history,
  rm_revolving_credit_summaries, rm_revolving_statements, rm_revolving_transactions, rm_upcoming_payments
  restart identity;
commit;
select (select count(*) from stored_events) as eventos, (select count(*) from event_streams) as streams,
       (select count(*) from rm_loan_summaries) as resumenes, (select count(*) from credit_products) as productos,
       (select count(*) from customer_credit_profiles) as clientes, (select count(*) from cooperative_members) as socios;
SQL
