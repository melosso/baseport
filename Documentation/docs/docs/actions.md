---
title: Actions
description: "Record-triggered steps: expressions, record updates and outbound HTTP requests"
---

# Actions

An action runs a list of steps when a record in its table is created, updated or deleted. Actions are managed under **Actions** in the console.

## Definition

| Setting | Values                                                                     |
| ------- | -------------------------------------------------------------------------- |
| Name    | Required, up to 128 characters                                             |
| Table   | Fixed after creation                                                       |
| Trigger | `onCreate` (When a record is created), `onUpdate`, `onDelete`              |
| Enabled | A disabled action enqueues nothing; queued runs complete without executing |
| Steps   | At least one                                                               |

Steps and expressions are validated on save.

## Steps

| Type            | Settings                                   | Effect                                                                                                                                                                   |
| --------------- | ------------------------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `runExpression` | `expr`                                     | Evaluates a JavaScript expression over the record                                                                                                                        |
| `updateRecord`  | `setJson`: field name to expression        | Merges the results into the record through the normal write path, including validation. Server-computed fields cannot be set. The update does not trigger actions again. |
| `httpRequest`   | `url`, `method`, `headers`, `bodyTemplate` | Sends a request. `bodyTemplate` maps JSON keys to expressions over the record; the body is sent as JSON for every method except `GET`                                    |

Expressions reference record fields by name. `httpRequest` methods: `GET`, `POST`, `PUT`, `PATCH`, `DELETE`. The request times out after 30 seconds; a non-2xx response fails the step.

`httpRequest` uses the outbound guard shared with proxy tables: private and loopback addresses are refused unless **Allow private targets** is on, the host is resolved once, and redirects are not followed.

## Runs

Each matching record event enqueues one run per enabled action. The scheduler processes due runs every 30 seconds, up to 50 per tick.

| Outcome                                | Result                                                                              |
| -------------------------------------- | ----------------------------------------------------------------------------------- |
| All steps succeed                      | `Done`                                                                              |
| A step fails                           | Retried after 1, 2, 4 and 8 minutes; `Failed` after 5 attempts, with the last error |
| Record or table deleted before the run | `Done`, no steps executed                                                           |
| HTTP write with an unknown outcome     | `Uncertain`, waits for an operator                                                  |

Steps run in order. A failing step stops the run, and a retry continues at that step. Completed steps are not rolled back.

An HTTP write without receiver deduplication becomes `Uncertain` when its response is lost or is not a success. Baseport does not send it again without a decision.

## Review a stopped run

The action list counts failed and uncertain runs under **Needs attention**. Open the action and select **Inspect** on a run to see its record, submission and form release.

| Decision           | Available for         | Result                                                                                           |
| ------------------ | --------------------- | ------------------------------------------------------------------------------------------------ |
| **Retry**          | `Failed`, `Uncertain` | Continues at the stopped step. For an uncertain run, first confirm that the receiver got nothing |
| **Mark delivered** | `Uncertain`           | Skips the delivered step and runs the remaining steps                                            |
| **Close run**      | `Failed`, `Uncertain` | Stops the run permanently                                                                        |

A decision never submits the form again. It is refused when the action changed after the run was queued. If the request body changed after the first attempt, the run stops again as `Uncertain`. Each decision is stored with the operator and added to the audit log.

:::warning
`onDelete` runs start after the record is deleted, so they complete without executing their steps.
:::
