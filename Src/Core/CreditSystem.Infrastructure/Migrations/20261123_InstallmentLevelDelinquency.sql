-- Migration: installment-level-delinquency
-- Aplicar con psql sobre la base real (credit). Idempotente.
-- 1) Cargo fijo por mora por producto (política de suscripción): 0 = sin cargo.
-- 2) Mora vigente e historial de atrasos en rm_loan_summaries (derivados de eventos; reconstruibles con projection/rebuild).
-- 3) El estado Delinquent pasa a PastDue; los estados son un conjunto cerrado (CHECK).

ALTER TABLE underwriting_policies
    ADD COLUMN IF NOT EXISTS late_fee_amount NUMERIC(18,2) NOT NULL DEFAULT 0;

ALTER TABLE rm_loan_summaries ADD COLUMN IF NOT EXISTS overdue_amount NUMERIC NOT NULL DEFAULT 0;
-- Fecha de vencimiento de la cuota vencida más antigua: DATE, como next_payment_date (viene del plan, sin zona).
ALTER TABLE rm_loan_summaries ADD COLUMN IF NOT EXISTS past_due_since DATE NULL;
DO $$
BEGIN
    IF (SELECT data_type FROM information_schema.columns
        WHERE table_name = 'rm_loan_summaries' AND column_name = 'past_due_since') = 'timestamp with time zone' THEN
        ALTER TABLE rm_loan_summaries ALTER COLUMN past_due_since TYPE DATE USING past_due_since::date;
    END IF;
END $$;
ALTER TABLE rm_loan_summaries ADD COLUMN IF NOT EXISTS max_days_past_due INTEGER NOT NULL DEFAULT 0;
ALTER TABLE rm_loan_summaries ADD COLUMN IF NOT EXISTS last_past_due_at TIMESTAMPTZ NULL;
ALTER TABLE rm_loan_summaries ADD COLUMN IF NOT EXISTS last_cured_at TIMESTAMPTZ NULL;

UPDATE rm_loan_summaries SET status = 'PastDue' WHERE status = 'Delinquent';

ALTER TABLE rm_loan_summaries DROP CONSTRAINT IF EXISTS ck_rm_loan_summaries_status;
ALTER TABLE rm_loan_summaries
    ADD CONSTRAINT ck_rm_loan_summaries_status
    CHECK (status IN ('Draft', 'Approved', 'Disbursing', 'Active', 'PastDue', 'Default', 'PaidOff', 'WrittenOff', 'Restructured'));

-- 4) Modalidad de recálculo del plan al abonar a capital (por préstamo): ReduceTerm (defecto) | ReduceInstallment.
ALTER TABLE rm_loan_summaries ADD COLUMN IF NOT EXISTS prepayment_recalculation VARCHAR(20) NOT NULL DEFAULT 'ReduceTerm';
ALTER TABLE rm_loan_summaries DROP CONSTRAINT IF EXISTS ck_rm_loan_summaries_prepayment_recalculation;
ALTER TABLE rm_loan_summaries
    ADD CONSTRAINT ck_rm_loan_summaries_prepayment_recalculation
    CHECK (prepayment_recalculation IN ('ReduceTerm', 'ReduceInstallment'));

-- 5) Una fila por cuota del plan (derivada de eventos; reconstruible con projection/rebuild).
CREATE TABLE IF NOT EXISTS rm_loan_installments (
    loan_id                  UUID          NOT NULL,
    installment_number       INTEGER       NOT NULL,
    due_date                 DATE          NOT NULL,
    status                   VARCHAR(10)   NOT NULL,
    scheduled                NUMERIC       NOT NULL,
    plan_interest            NUMERIC       NOT NULL DEFAULT 0,
    plan_principal           NUMERIC       NOT NULL DEFAULT 0,
    interest_paid            NUMERIC       NOT NULL DEFAULT 0,
    principal_paid           NUMERIC       NOT NULL DEFAULT 0,
    interest_due             NUMERIC       NOT NULL DEFAULT 0,
    principal_due            NUMERIC       NOT NULL DEFAULT 0,
    late_fee_pending         NUMERIC       NOT NULL DEFAULT 0,
    penalty_interest_pending NUMERIC       NOT NULL DEFAULT 0,
    late_fee_charged         BOOLEAN       NOT NULL DEFAULT FALSE,
    penalty_accrued_through  DATE          NULL,
    updated_at               TIMESTAMPTZ   NOT NULL DEFAULT NOW(),
    PRIMARY KEY (loan_id, installment_number),
    CONSTRAINT ck_rm_loan_installments_status CHECK (status IN ('Pending', 'Partial', 'Paid', 'PastDue'))
);
CREATE INDEX IF NOT EXISTS ix_rm_loan_installments_status ON rm_loan_installments (status) WHERE status = 'PastDue';
