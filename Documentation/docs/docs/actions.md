---
title: Actions
description: "Automations without scripts: triggers, branches, loops, waits, requests and run history"
---

# Actions

An action runs steps after a trigger. Actions are managed under **Actions** in the console.

## Create and publish

**New action** requires a name, a trigger and a table. The table is fixed. Steps are added on the canvas and edited in the panel beside it.

| Control      | Effect                                                                                        |
| ------------ | --------------------------------------------------------------------------------------------- |
| **Save**     | Stores the draft. Live runs are not affected                                                  |
| **Test**     | Runs the draft with sample values. It reads existing records, saves nothing and sends nothing |
| **Publish**  | Checks every step, then makes the draft the live version. The first publication turns it on   |
| **History**  | Displays the published versions. A version can be copied to the draft                         |
| **Turn off** | Starts no new runs. Queued runs do not continue                                               |

A run uses the version it started with, also if a newer version is published during the run.

## Triggers

| Trigger                               | Starts                                                                                         |
| ------------------------------------- | ---------------------------------------------------------------------------------------------- |
| A record is created, updated, deleted | After the change is saved                                                                      |
| On a schedule                         | At the chosen times in the chosen time zone. After an outage, the latest missed time runs once |
| Someone presses a button in an app    | For the row of the button. See [Run an action from a row](/docs/apps#run-an-action-from-a-row) |
| Another system sends a webhook        | After an accepted request                                                                      |

Changes made by an action do not start other actions.

### Webhooks

**Create key** in the trigger panel creates the key. The key is displayed once. Replacing the key invalidates the old key immediately.

```bash
curl -X POST https://example.com/api/hooks/ACTION_ID \
  -H "Authorization: Bearer $HOOK_KEY" \
  -H "X-Event-Id: shipment-1842" \
  -H "Content-Type: application/json" \
  -d '{"reference": "PO-1042"}'
```

| Status | Meaning                                                                       |
| ------ | ----------------------------------------------------------------------------- |
| `202`  | Accepted. The same event ID with the same body returns the same run           |
| `400`  | `X-Event-Id` is missing, or a declared field is missing or has the wrong type |
| `401`  | The key is wrong, or the action is off                                        |
| `409`  | The event ID was used before with a different body                            |
| `413`  | The body is larger than 64 KB                                                 |
| `429`  | More than 120 requests in a minute                                            |

A repeated event is recognized until its run is removed. Finished runs are removed with the audit log, after the retention period in **Settings**.

## Steps

| Step                   | Effect                                                                                                |
| ---------------------- | ----------------------------------------------------------------------------------------------------- |
| **Branch**             | Runs the first path with a true condition, otherwise the steps under **Otherwise**                    |
| **Continue only if**   | Stops the run, or the current item, when the condition is false                                       |
| **Find records**       | Reads up to 200 records that match the filters                                                        |
| **Create a record**    | Adds a record through the normal validation                                                           |
| **Update a record**    | Changes the record from the trigger, or one record that matches the filters                           |
| **Send a request**     | Calls another system, through a connection or an address. Can read fields or a list from the response |
| **Repeat for each**    | Runs steps for each item of an earlier list, up to 1,000 items. Loops cannot contain loops            |
| **Ask for a decision** | Waits until a reviewer approves, returns or rejects the record                                        |
| **Wait**               | Continues later, after at most 30 days. The wait survives a restart                                   |
| **Calculate a value**  | Stores the result of a formula for later steps                                                        |

An action has at most 100 steps.

Baseport sends no e-mail. To notify people, send a request to a mail or chat service. Use a [connection](/docs/import#connections) for its credential: the run history does not contain the credential.

The [outbound restrictions](/docs/proxy-tables#outbound-restrictions) apply to requests. A request times out after 30 seconds.

### Values and formulas

A value is fixed text, a value from the trigger or an earlier step, or a formula. Conditions compare two values. Formulas use these references:

| Reference               | Value                                               |
| ----------------------- | --------------------------------------------------- |
| `data.Total`            | Field of the record                                 |
| `data["Unit price"]`    | Field whose name contains a space                   |
| `event.reference`       | Field of the webhook, or `recordId`, `user`, `date` |
| `steps.step2.count`     | Result of an earlier step                           |
| `steps.step2.first.Sku` | Field of the first record that was found            |
| `item.sku`              | Field of the current item in a loop                 |

## Ask for a decision

This step sends the record to one reviewer and waits for the decision. It requires a trigger with a record and cannot run inside a loop. The editor adds a **Branch** after it with a path for approval.

| Setting                         | Effect                                                                                                |
| ------------------------------- | ----------------------------------------------------------------------------------------------------- |
| **Reviewer**                    | The account that decides, under **Requests** at `/portal/reviews`                                     |
| **The reviewer sees**           | The fields on the review page. Other fields and their files are not available                         |
| **Lines**                       | A table whose records refer to this record, such as order lines. At most 200 lines                    |
| **Requester field**             | A text field with an account ID. Empty: the account that submitted the form                           |
| **Due after**, **Remind after** | Marks the request on the **Requests** page                                                            |
| **Expires after**               | Ends the wait with the outcome `expired`, after at most 30 days. An expired request is never approved |

| Decision    | Result                                                                         |
| ----------- | ------------------------------------------------------------------------------ |
| **Approve** | The run continues with the outcome `approved`                                  |
| **Reject**  | Needs a reason. The run continues with the outcome `rejected`                  |
| **Return**  | Needs a reason. The requester corrects the record, and the action starts again |

Later steps can use the decision, the reason and the reviewer. The request displays the decision and the reason to the requester.

- A decision applies to the reviewed content. A change to the record or its lines closes the review and starts the action again within 30 seconds.
- Someone who submitted or edited the record through a form cannot decide on it. Changes made in the console or through the API are not attributed to a person.
- The reviewer must be active and have the customer scope of the record. Otherwise the step fails and the steps after it do not run.
- To assign a waiting request to another reviewer, open **Runs**, select **Inspect**, then **Reassign**. The link of the earlier reviewer becomes invalid.
- Decisions are blocked while the action is off.

To escalate, add a path for the outcome `expired` and send a request or ask another reviewer.

## Runs

Each matching record event queues one run per enabled action. The scheduler starts due runs every 30 seconds, up to 50 at a time.

| Outcome                            | Result                                                                              |
| ---------------------------------- | ----------------------------------------------------------------------------------- |
| All steps succeed                  | `Done`                                                                              |
| A step fails                       | Retried after 1, 2, 4 and 8 minutes; `Failed` after 5 attempts, with the last error |
| An item of a loop fails            | The other items continue. A retry runs only the failed items                        |
| HTTP write with an unknown outcome | `Uncertain`, waits for an operator                                                  |

A failed step stops the run. A retry continues at that step. Completed steps are not repeated and not rolled back.

**The receiver supports Idempotency-Key** (`"supportsIdempotency": true`) allows automatic retries of an HTTP write. Turn it on if the receiver ignores repeated requests with the same `Idempotency-Key` header. Baseport sends one key per run and step, also after a restart. Without this setting, an HTTP write becomes `Uncertain` if its response is lost or is not a success. Baseport does not repeat it without a decision.

## Review a stopped run

**Needs attention** in the action list is the number of failed and uncertain runs. **Runs > Inspect** displays the record, the submission and the input, output and error of each step, without credentials.

| Decision           | Available for         | Result                                                                                           |
| ------------------ | --------------------- | ------------------------------------------------------------------------------------------------ |
| **Retry**          | `Failed`, `Uncertain` | Continues at the stopped step. For an uncertain run, first confirm that the receiver has no data |
| **Mark delivered** | `Uncertain`           | Skips the delivered step and runs the remaining steps                                            |
| **Close run**      | `Failed`, `Uncertain` | Stops the run permanently                                                                        |

A decision does not submit the form again. A decision is refused if the action changed after the run was queued. If the request body changed after the first attempt, the run stops again as `Uncertain`. The audit log contains each decision and its operator.

## Actions from earlier versions

Actions from the earlier editor run unchanged. The editor displays them as steps. Publishing converts them to versioned actions.
