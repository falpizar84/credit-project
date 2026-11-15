-- Migration: 20261115_ContractCreatedCustomerIndex
-- Purpose : CreateContractCommandHandler decide la regla de préstamos activos desde el event store (D-00):
--           busca los streams de un cliente por el evento ContractCreated en lugar de rm_loan_summaries.
--
-- Rollback:
--   DROP INDEX IF EXISTS idx_stored_events_contract_created_customer;

CREATE INDEX IF NOT EXISTS idx_stored_events_contract_created_customer
    ON stored_events ((event_data->>'customerId'))
    WHERE event_type = 'ContractCreated';
