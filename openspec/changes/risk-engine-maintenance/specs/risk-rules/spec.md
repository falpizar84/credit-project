## ADDED Requirements

### Requirement: List and retrieve risk rules
The system SHALL expose `GET /api/v1/risk-rules` returning all risk rules and `GET /api/v1/risk-rules/{id}` returning a single rule with its name, type, target field, parameters, weight, and creation date.

#### Scenario: List rules
- **WHEN** `GET /api/v1/risk-rules` is called
- **THEN** the system SHALL return 200 with all stored rules

#### Scenario: Get existing rule
- **WHEN** `GET /api/v1/risk-rules/{id}` is called with an existing id
- **THEN** the system SHALL return 200 with that rule

#### Scenario: Get unknown rule
- **WHEN** `GET /api/v1/risk-rules/{id}` is called with an id that does not exist
- **THEN** the system SHALL return 404 Not Found

---

### Requirement: Update a risk rule
The system SHALL expose `PUT /api/v1/risk-rules/{id}` to modify the name, type, target field, parameters, and weight of a rule. The same validation as rule creation SHALL apply (positive weight, supported type). An update MUST be rejected when the rule belongs to any matrix whose status is `Active` or `Superseded`.

#### Scenario: Successful rule update
- **WHEN** a valid update is sent for a rule that is not in any matrix, or only in `Draft` matrices
- **THEN** the system SHALL persist the changes and return 200 with the updated rule

#### Scenario: Update rejected for rule in a non-draft matrix
- **WHEN** an update is sent for a rule that belongs to an `Active` or `Superseded` matrix
- **THEN** the system SHALL return 409 Conflict and leave the rule unchanged

#### Scenario: Update with invalid weight or type
- **WHEN** an update has a weight of zero or less, or an unknown rule type
- **THEN** the system SHALL return 400 Bad Request

#### Scenario: Update unknown rule
- **WHEN** an update is sent for an id that does not exist
- **THEN** the system SHALL return 404 Not Found

---

### Requirement: Delete a risk rule
The system SHALL expose `DELETE /api/v1/risk-rules/{id}`. A rule referenced by any risk matrix, in any status, MUST NOT be deleted.

#### Scenario: Successful rule deletion
- **WHEN** `DELETE /api/v1/risk-rules/{id}` is called for a rule that no matrix references
- **THEN** the system SHALL delete it and return 204 No Content

#### Scenario: Delete rejected for referenced rule
- **WHEN** `DELETE /api/v1/risk-rules/{id}` is called for a rule referenced by any matrix, in any status including `Draft`
- **THEN** the system SHALL return 409 Conflict with error code `RiskRule.InUse`, keep the rule and all matrix references intact, and include a message stating that the rule cannot be deleted because it is referenced by matrices

#### Scenario: Delete rejection identifies referencing matrices
- **WHEN** a delete is rejected because the rule is referenced
- **THEN** the error message SHALL list each referencing matrix by name, version, and status

#### Scenario: Delete unknown rule
- **WHEN** `DELETE /api/v1/risk-rules/{id}` is called with an id that does not exist
- **THEN** the system SHALL return 404 Not Found

---

### Requirement: List and retrieve risk matrices
The system SHALL expose `GET /api/v1/risk-matrices`, optionally filtered by `status`, returning matrix summaries (id, name, version, status, thresholds, creation date). The system SHALL expose `GET /api/v1/risk-matrices/{id}` returning the matrix detail, including its rules ordered by `Order` with each rule's weight, and its pricing bands.

#### Scenario: List all matrices
- **WHEN** `GET /api/v1/risk-matrices` is called without filters
- **THEN** the system SHALL return 200 with all matrices in any status

#### Scenario: List matrices by status
- **WHEN** `GET /api/v1/risk-matrices?status=Active` is called
- **THEN** the system SHALL return 200 with only matrices whose status is `Active`

#### Scenario: Get matrix detail
- **WHEN** `GET /api/v1/risk-matrices/{id}` is called with an existing id
- **THEN** the system SHALL return 200 with the matrix, its ordered rules, and its pricing bands

#### Scenario: Get unknown matrix
- **WHEN** `GET /api/v1/risk-matrices/{id}` is called with an id that does not exist
- **THEN** the system SHALL return 404 Not Found

---

### Requirement: Create a new version of a risk matrix
The system SHALL expose `POST /api/v1/risk-matrices/{id}/new-version` to create a new `Draft` matrix from an existing matrix in any status. The new matrix SHALL have `Version` equal to the source version plus one. The request MAY override name, thresholds, rule ids, and pricing bands; omitted values SHALL be copied from the source. The source matrix SHALL NOT be modified. Domain invariants for matrix creation (approve threshold greater than reject threshold, at least one rule, existing rules) SHALL apply.

#### Scenario: New version with no changes
- **WHEN** `POST /api/v1/risk-matrices/{id}/new-version` is called with an empty body
- **THEN** the system SHALL create a `Draft` matrix with the source's data and `Version = source.Version + 1`, return 201, and leave the source unchanged

#### Scenario: New version with overrides
- **WHEN** the request overrides thresholds and rule ids
- **THEN** the new `Draft` SHALL contain the overridden values and copy the rest from the source

#### Scenario: New version with invalid thresholds
- **WHEN** the resulting approve threshold is less than or equal to the reject threshold
- **THEN** the system SHALL return 400 Bad Request and create nothing

#### Scenario: New version referencing unknown rule
- **WHEN** the request includes a rule id that does not exist
- **THEN** the system SHALL return 404 Not Found and create nothing

#### Scenario: New version of unknown matrix
- **WHEN** the source id does not exist
- **THEN** the system SHALL return 404 Not Found

---

### Requirement: Delete a draft risk matrix
The system SHALL expose `DELETE /api/v1/risk-matrices/{id}`. Only matrices in `Draft` status MUST be deletable. Deleting a matrix SHALL remove its rule associations but not the rules themselves.

#### Scenario: Successful draft deletion
- **WHEN** `DELETE /api/v1/risk-matrices/{id}` is called for a `Draft` matrix
- **THEN** the system SHALL delete it and return 204 No Content, and the referenced rules SHALL remain

#### Scenario: Delete rejected for active or superseded matrix
- **WHEN** `DELETE /api/v1/risk-matrices/{id}` is called for a matrix with status `Active` or `Superseded`
- **THEN** the system SHALL return 422 Unprocessable Entity and keep the matrix

#### Scenario: Delete unknown matrix
- **WHEN** `DELETE /api/v1/risk-matrices/{id}` is called with an id that does not exist
- **THEN** the system SHALL return 404 Not Found

## MODIFIED Requirements

### Requirement: Create a risk matrix
The system SHALL allow creating a `RiskMatrix` that groups one or more existing `RiskRule` references, assigns `AutoApproveThreshold` and `AutoRejectThreshold` score values, and optionally defines pricing bands (`PricingBands`, each with score range, interest rate and maximum amount). The matrix SHALL have a `Version` integer starting at 1 and a status of `Draft` on creation.

#### Scenario: Successful matrix creation
- **WHEN** a `RiskMatrix` is created with at least one existing rule, valid thresholds, and the approve threshold greater than the reject threshold
- **THEN** the matrix is stored with Status `Draft` and Version 1

#### Scenario: Matrix created with pricing bands
- **WHEN** a `RiskMatrix` is created with a list of pricing bands
- **THEN** the matrix is stored with those bands and they are returned by `GET /api/v1/risk-matrices/{id}`

#### Scenario: Matrix with overlapping thresholds rejected
- **WHEN** `AutoApproveThreshold` is less than or equal to `AutoRejectThreshold`
- **THEN** the system SHALL return 400 Bad Request

#### Scenario: Matrix with no rules rejected
- **WHEN** a `RiskMatrix` is created with an empty rules list
- **THEN** the system SHALL return 400 Bad Request

#### Scenario: Matrix referencing unknown rule rejected
- **WHEN** a `RiskMatrix` is created with a rule id that does not exist
- **THEN** the system SHALL return 404 Not Found and create nothing

---

### Requirement: Risk matrix is versioned
The system SHALL record the version of the `RiskMatrix` on every `RiskEvaluation` so that evaluations remain auditable. Risk matrices are immutable once they leave `Draft`: they are not modified in place; a change is made by creating a new version through `POST /api/v1/risk-matrices/{id}/new-version`, which increments the version number relative to its source.

#### Scenario: Evaluation records matrix version
- **WHEN** a `RiskEvaluation` is created using a `RiskMatrix` at version N
- **THEN** the evaluation stores `RiskMatrixId` and `RiskMatrixVersion = N`

#### Scenario: Changing a matrix creates a new version
- **WHEN** a new version is created from an existing matrix at version N
- **THEN** the new matrix has `Version = N + 1` and Status `Draft`, and the source matrix is unchanged

#### Scenario: No in-place update of matrices
- **WHEN** a client attempts `PUT /api/v1/risk-matrices/{id}`
- **THEN** the route SHALL NOT exist and the system SHALL NOT modify any matrix in place
