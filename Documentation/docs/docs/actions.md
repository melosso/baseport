---
title: Actions
description: "Automations without scripts: triggers, branches, loops, waits, requests and run history"
---

# Actions

An action runs steps after a record change, on a schedule, when somebody presses a button in an app, or when another system calls it. Actions are managed under **Actions** in the console.

## Create and publish

Select **New action**, then choose a name, a trigger and a table. The table cannot be changed later. Add steps on the canvas and edit the selected step in the panel beside it.

| Control      | Effect                                                                                        |
| ------------ | --------------------------------------------------------------------------------------------- |
| **Save**     | Stores the draft. Live runs are not affected                                                  |
| **Test**     | Runs the draft with sample values. It reads existing records, saves nothing and sends nothing |
| **Publish**  | Checks every step, then makes the draft the live version. The first publication turns it on   |
| **History**  | Lists the published versions. A version can be copied to the draft                            |
| **Turn off** | Starts no new runs. Queued runs do not continue                                               |

A run keeps the version it started with, also when a newer version is published while it waits.

## Triggers

| Trigger                               | Starts                                                                                         |
| ------------------------------------- | ---------------------------------------------------------------------------------------------- |
| A record is created, updated, deleted | After the change is saved                                                                      |
| On a schedule                         | At the chosen times in the chosen time zone. After an outage, the latest missed time runs once |
| Someone presses a button in an app    | For the row on which the button is pressed. See [Apps](./apps.md)                              |
| Another system sends a webhook        | After an accepted request                                                                      |

Changes made by an action do not start other actions.

### Webhooks

Select **Create key** in the trigger panel. The key is shown once and only its hash is stored. Replacing it stops the old key immediately.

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

A repeated event is recognized while its run is kept. Finished runs are removed with the audit log, after the retention period in **Settings**.

## Steps

| Step                   | Effect                                                                                                |
| ---------------------- | ----------------------------------------------------------------------------------------------------- |
| **Branch**             | Runs the first path whose condition is true, otherwise the steps under **Otherwise**                  |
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

Baseport sends no e-mail. To notify people, send a request to a mail or chat service. Use a connection for its credential: the credential stays on the server and does not appear in the run history.

Requests use the outbound guard shared with proxy tables: private addresses are refused unless **Allow private targets** is on, and redirects are not followed. A request times out after 30 seconds.

### Values and formulas

A value is fixed text, a value from the trigger or an earlier step, or a formula. Conditions compare two values. For anything else, use a formula:

| Reference               | Value                                               |
| ----------------------- | --------------------------------------------------- |
| `data.Total`            | Field of the record                                 |
| `data["Unit price"]`    | Field whose name contains a space                   |
| `event.reference`       | Field of the webhook, or `recordId`, `user`, `date` |
| `steps.step2.count`     | Result of an earlier step                           |
| `steps.step2.first.Sku` | Field of the first record that was found            |
| `item.sku`              | Field of the current item in a loop                 |

## Ask for a decision

This step shows the record to one reviewer and waits. It needs a trigger that has a record, and cannot run inside a loop. The editor adds a **Branch** after it with a path for approval.

| Setting                         | Effect                                                                                                |
| ------------------------------- | ----------------------------------------------------------------------------------------------------- |
| **Reviewer**                    | The account that decides. It signs in and opens **Requests** at `/portal/reviews`                     |
| **The reviewer sees**           | The fields on the review page. Other fields and their files stay hidden                               |
| **Lines**                       | A table whose records refer to this record, such as order lines. At most 200 lines                    |
| **Requester field**             | A text field that holds an account ID. Empty uses the account that submitted the form                 |
| **Due after**, **Remind after** | Marks the request on the **Requests** page. Baseport sends no e-mail                                  |
| **Expires after**               | Ends the wait with the outcome `expired`, after at most 30 days. An expired request is never approved |

| Decision    | Result                                                                         |
| ----------- | ------------------------------------------------------------------------------ |
| **Approve** | The run continues with the outcome `approved`                                  |
| **Reject**  | Needs a reason. The run continues with the outcome `rejected`                  |
| **Return**  | Needs a reason. The requester corrects the record, and the action starts again |

Later steps can use the decision, the reason and the reviewer. The requester sees the decision and the reason.

- A decision applies only to the content that the reviewer saw. A change to the record or its lines closes the review and starts the action again, within about 30 seconds.
- Someone who submitted or edited the record through a form cannot decide on it. Changes made in the console or through the API are not attributed to a person.
- The reviewer must be active and have the customer scope of the record. Otherwise the step fails and the steps after it do not run.
- To give a waiting request to someone else, open **Runs**, select **Inspect**, then **Reassign**. The link of the earlier reviewer stops working.
- Turning the action off blocks decisions until it is on again.

To escalate, add a path for the outcome `expired` and send a request or ask another reviewer.

## Runs

Each matching record event enqueues one run per enabled action. The scheduler processes due runs every 30 seconds, up to 50 per tick.

| Outcome                            | Result                                                                              |
| ---------------------------------- | ----------------------------------------------------------------------------------- |
| All steps succeed                  | `Done`                                                                              |
| A step fails                       | Retried after 1, 2, 4 and 8 minutes; `Failed` after 5 attempts, with the last error |
| An item of a loop fails            | The other items continue. A retry runs only the failed items                        |
| HTTP write with an unknown outcome | `Uncertain`, waits for an operator                                                  |

A failing step stops the run, and a retry continues at that step. Completed steps are not repeated and not rolled back.

Turn on **The receiver supports Idempotency-Key** when the other system ignores repeated requests with the same `Idempotency-Key` header. An HTTP write without it becomes `Uncertain` when its response is lost or is not a success. Baseport does not send it again without a decision.

## Review a stopped run

The action list counts failed and uncertain runs under **Needs attention**. Open the action and select **Runs**, then **Inspect** to see the record, the submission and each step with its input, output and error. Credentials are removed from this history.

| Decision           | Available for         | Result                                                                                           |
| ------------------ | --------------------- | ------------------------------------------------------------------------------------------------ |
| **Retry**          | `Failed`, `Uncertain` | Continues at the stopped step. For an uncertain run, first confirm that the receiver got nothing |
| **Mark delivered** | `Uncertain`           | Skips the delivered step and runs the remaining steps                                            |
| **Close run**      | `Failed`, `Uncertain` | Stops the run permanently                                                                        |

A decision never submits the form again. It is refused when the action changed after the run was queued. If the request body changed after the first attempt, the run stops again as `Uncertain`. Each decision is stored with the operator and added to the audit log.

## Actions from earlier versions

Actions built with the earlier editor keep running unchanged. Opening one shows it as steps. Publishing it converts it to a versioned action.
