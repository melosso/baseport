---
title: Forms and embeds
description: "Public pages and script-tag embeds over a table"
---

# Forms and embeds

A form gives its audience access to selected operations on a table. Forms are managed under **Forms** in the console and served from `/api/forms/{formId}`.

The console generates an embed tag for each published form. The form renders at the position of the tag.

```html
<script src="https://baseport.example.com/embed.js?id=Kf3nQ8xR2vLm"></script>
```

## Kinds

A form has one of two kinds. The kind and the table are fixed at creation.

| Kind     | Contents                                                                          |
| -------- | --------------------------------------------------------------------------------- |
| **form** | Fields with the actions `submit`, `lookup`, `view` and `update`, each enabled separately |
| **list** | A paged, searchable table with the configured columns                             |

List columns and lookup results display the label of a referenced record if the visitor may read that record, otherwise its ID. Forms published by an older version display IDs until they are published again.

**Read only** renders values without inputs and refuses writes. An unpublished form returns `404`.

## Drafts and publication

**New form** requires a source table and a kind. **Create draft** generates the initial fields. Edits are local to the open page until they are saved.

| Control                            | Effect                                                                                   |
| ---------------------------------- | ---------------------------------------------------------------------------------------- |
| **Save draft**, Ctrl+S             | Saves the draft. The live form does not change                                           |
| **Discard**                        | Restores the last saved draft                                                            |
| **Test**                           | Runs the current design, including unsaved edits. Saves nothing                          |
| **Design**                         | Returns to editing and discards the sample answers                                       |
| **Review**, **Save and review**    | Displays the audience, fields, actions, destinations and access changes to confirm       |
| **Publish**                        | Makes the reviewed draft live                                                            |
| **Open live form**, **Copy live link** | Use the published version. Located under **Settings**                                |
| **Withdraw**                       | Closes visitor access. Records are retained                                              |
| **History**                        | **Inspect** a version, then **Restore to draft**. Publish the draft to make it live      |

**Test** sends the sample answers to the server to evaluate conditions: use fictitious answers. Uploads, live reference searches, redirects and submission are disabled. A form with custom buttons has a separate **Check answers** button.

If saving fails: keep the tab open and select **Retry save**. If another editor saved first: copy the required changes from **Compare drafts**, then select **Reload saved draft**. Reloading discards local edits.

### Release approval

**Release approval** (**Settings > Host**) requires a second admin to approve every form version.

1. Save the draft, select **Review**, then **Request approval**.
2. Another admin opens the form, selects **Review** and approves or rejects the draft.
3. Publish the approved draft.

- The requester and the last editor of the draft cannot approve it.
- An approval applies to one exact draft. An edit or a changed binding, workflow or destination cancels it.
- An approval is invalid if the reviewer is disabled or is not an admin.
- **Withdraw** does not require approval.
- Every admin can change the policy. The audit log records each change.

At least two admins must be enabled. The API refuses:

- the setting, if fewer than two admins are enabled;
- a review request that no other admin can decide;
- deletion of an admin's own account, if fewer than two admins would remain.

`baseport accounts demote` does not check this minimum.

## Design

### Arrange fields

**Add** contains a search over fields and components. Selecting a field that is already on the form moves the selection to it.

| Task                    | Control                                                                                     |
| ----------------------- | ------------------------------------------------------------------------------------------- |
| Edit a field            | Click, tap, Enter or Space on the canvas. Properties: label, help text, default, input rules |
| Move a field            | Drag it, or use **Move** in its properties                                                  |
| Place fields side by side | Drop a field on the right edge of another field. Set **Group title** and **Width**        |
| Revert or repeat        | **Undo** and **Redo**, for field edits and settings                                         |
| Edit multi-column rows  | **Settings > Advanced layout**                                                              |

The context menu of a field contains the same actions. On a phone, **More** contains settings and device width.

### Add blocks

**Add** places a new component below the selected item.

| Component          | Purpose                                                           |
| ------------------ | ----------------------------------------------------------------- |
| Text               | A heading, instructions, or both                                  |
| Group              | Fields in a titled box                                            |
| Section            | Rows with one shared condition                                    |
| Line items         | Rows saved in a list field of the same record                     |
| Linked records     | Rows saved in another table                                       |
| Calculated value   | A result based on the answers                                     |
| Button, Button bar | Submit, clear, cancel, validate, open a link or run an expression |

A field of type **Object** displays one input per member. A required member needs an answer if any member of the object has one. New forms omit objects without members, because their input is raw JSON.

### Field settings

`layout.fieldSettings` contains overrides by field name: `label`, `helpText`, `defaultValue`, `required`, `readOnly` and, for references, `referenceLabel`. Two references to the same table can use different labels, such as a product code and a product name. A label field cannot have a field rule. Lookup results and list columns have their own settings.

- Table requirements and read-only rules apply to every form.
- A form can require an optional field while the field is visible.
- A field required by the table must be visible on a submission form, unless the server supplies its value.
- A required read-only field needs a default.
- Form defaults are public. Use them for ordinary, unconditional inputs. Use table defaults for fields outside the layout.
- The server ignores submitted values for removed or read-only fields.

### Confirmation

| Setting                                             | Key                     | Limit          |
| --------------------------------------------------- | ----------------------- | -------------- |
| **Button text**, on the submit button               | `config.submitLabel`    | 40 characters  |
| **Message after sending**, on the submit button     | `config.successMessage` | 500 characters |

The message is displayed with **Send another response** after a successful submission. An address under **Settings > Advanced > Open another page** replaces both.

### Conditions

A condition displays a field for a given answer. Example: request Details if Country is **Other**.

1. Place **Details** on its own line, select it and open **Conditions**.
2. Set **Show this field when** to **Country** and **Answer is** to **Other**.
3. Select **Apply conditions**.
4. Optional: turn on **Required when visible** in the field properties.

Fields in a group share one condition, set by **Show this group when**. **Always visible** removes a condition.

- A missing, blank or inactive answer does not satisfy a condition, including a `!==` comparison.
- Hiding a field clears its input. If a required field becomes visible again, it needs a new answer.
- On create, the server discards answers to inactive fields. On edit, it retains their stored values and rejects changes to them.
- Expressions use explicit references such as `data.Country`. Cycles and dynamic lookups such as `data[data.Key]` prevent publication.

An internal field, such as Status, does not belong in the layout. Set its table default.

### Steps and review

A **Step title** on the first field of a step starts a step. The step contains every row up to the next step title. Rows before the first title are displayed under **Your details**. **Move step up** and **Move step down** move all rows of a step. An empty title removes the step. The title of a top-level row is also available under **Settings > Advanced**.

| Control        | Effect                                                                                            |
| -------------- | ------------------------------------------------------------------------------------------------- |
| **Next**       | Checks the current answers                                                                        |
| **Back**       | Retains active answers, including repeated rows                                                   |
| **Edit**       | On **Review answers**, opens the step for correction                                              |
| **Submit**, **Save changes** | Writes the records                                                                  |

A step without visible questions is skipped and excluded from the step count. The review excludes inactive answers and passwords. Closing the page discards unsent changes.

In the document, a step is a property of a top-level layout row: `"step": {"id": "delivery0001", "title": "Delivery"}`. The title has 1 to 120 characters. The server assigns an omitted ID. Retain the ID when moving or renaming a step. Apply `showIf` to individual rows. The server validates all active answers together, regardless of client navigation.

### Repeated rows

| Block              | Storage                                    | Row limit                                                                       |
| ------------------ | ------------------------------------------ | ------------------------------------------------------------------------------- |
| **Line items**     | An array field with members on the parent  | The maximum of the array field, default 1,000                                   |
| **Linked records** | Another table                              | `table.maxChildOperations` in the schema, for all linked changes in a submission |

**Section title** (**Settings > Advanced**) sets the heading. The review displays subtotals such as `SUM(Items, 'Quantity')`. Displayed totals are informational.

## Linked records

A **Linked records** block displays rows of another table with a reference field to the table of this form, such as order lines. Its settings are the child table, the reference field and the columns.

| Action | Behavior                                                                                   |
| ------ | ------------------------------------------------------------------------------------------ |
| Submit | Saves the parent, child rows and attachments in one local transaction                      |
| Lookup | Displays the existing rows of the found record, read-only, ordered by the first column     |

**Fewest rows** and **Most rows** limit the rows of one submission or edited record. `1` and `1` require exactly one row.

Lookup reads rows from `GET /api/forms/{formId}/child/{tableId}?refId={recordId}` with the `childToken` of the lookup response in the `X-Form-Parent` header. The embed sends the header. The token expires after ten minutes and is valid for one parent, caller, form revision and HTTP method. A lookup token cannot add rows. Password fields are never returned.

### Reuse a form for the rows

Several forms can share one row form, such as an affected asset on both a ticket and an equipment request.

1. Create a form on the child table without the reference field.
2. Under **Settings**, set **Audience** to **Only in apps** and **Submitted** to the parent table, then publish.
3. In the containing form, add a **Linked records** block and select the form under **Row form**.

Visitors add and edit each row in a dialog with the labels, help, defaults, requirements and conditions of the row form. The containing form and its rows are saved together or not at all.

The containing form uses the selected version. **Use version N** in the block selects a newer one. Withdrawing the row form closes every form that contains it. To reopen them, publish the row form, select the new version and publish the containing form.

A row form supports the submit action. It cannot have steps, buttons, files, a redirect, an owner, pricing or rows of its own. The containing form requires sign-in.

## Who can use a form

`config.audience` sets the audience. The audience applies to the whole form: hosted page, schema, references and child requests.

| Audience             | Value           | Access                                                                                          |
| -------------------- | --------------- | ----------------------------------------------------------------------------------------------- |
| **Public**           | `public`        | Everyone, without a user, role or customer scope. The default if the setting is absent          |
| **Sign-in required** | `authenticated` | Accounts with a current session. Requires public authentication                                 |
| **Only in apps**     | `distribution: "apps"` on the document | Signed-in members of [apps](/docs/apps) that use the form |

An operator who opens a public form has visitor access.

`authenticated` accepts the user access token as a Bearer token or a same-origin session cookie. Do not put tokens in URLs. It refuses anonymous and disabled accounts, expired or revoked sessions, accounts with a required password change, and static API keys. The script embed uses same-origin cookies and displays a sign-in link to the hosted form. A protected form returns `404` to an unauthenticated caller.

After an audience is set, every edit must include it. To reopen a protected form, select `public` explicitly.

With **Only in apps**, the hosted page, the embed and `/api/forms/{formId}` return `404`. An update without `distribution` retains the current setting. To reopen the link, select another audience and publish.

Table and field rules apply to every form. The server filters rows before lookup and paging, removes restricted values, checks submitted references and enforces customer scope on writes. A scoped table requires an authenticated form. If a form does not work after an upgrade: check the audience, access rules and proxy method, then publish again.

## Action methods

| Action | Route under `/api/forms/{formId}` |
| ------ | --------------------------------- |
| Submit | `POST /form`                      |
| Lookup | `GET /form`                       |
| List   | `GET /list`                       |

Child routes use the method of the parent action. Reference search requires an editable input on a form with submit or update enabled. Publishing a form does not change the records API or token permissions.

A [proxy table](/docs/proxy-tables) requires a `GET` operation for lookup or list, and a `POST`, `PUT` or `PATCH` target for submission. `PUT` and `PATCH` targets require an authenticated audience. Visitors submit with `POST` in all cases. A `PATCH` target does not allow visitors to edit records.

## View and edit your own records

Signed-in visitors can view and edit the records they created in a local table.

| Setting                | Value                                                                                        |
| ---------------------- | -------------------------------------------------------------------------------------------- |
| Audience               | **Sign-in required**                                                                         |
| **View own records**   | A text field for the owner. The server stores the account ID in it                           |
| **Edit own records**   | Accepts changes                                                                              |
| **Editable statuses**  | Optional. A text or select field, and the values that allow editing. Unset allows any status |

The owner, scope and status fields do not belong in the layout. A status field needs a table default, such as `Pending`. Existing records are visible after their owner field is filled.

```json
{
    "actions": ["submit", "lookup", "view", "update"],
    "config": {
        "audience": "authenticated",
        "ownerField": "Owner",
        "statusField": "Status",
        "editableStatuses": ["Pending"],
        "matchFields": ["Reference"],
        "resultFields": ["Reference"]
    }
}
```

The record page is `/f/{formId}?record={recordId}`. **Open record** links to it after a submission or a successful lookup. Sign-in returns to the same path. Same-origin password sign-in uses `POST /api/auth/v1/login?form={formId}&record={recordId}`, which returns a relative `returnTo` path and HTTP-only session cookies. The login route without these parameters returns tokens.

For API clients:

1. Send `GET /api/forms/{formId}/form/{recordId}` with the session. The response contains `recordId`, `publishedRevision`, `canUpdate`, the permitted `parent` values and `children` by component ID. Each line has `id` and `data`. The response has an `ETag` header.
2. If `canUpdate` is true: send `PATCH` to the same URL with that exact tag in `If-Match` and a new UUID v4 in `Idempotency-Key`. Include changes only. A replaced private attachment is sent as multipart, in the format of a [complete submission](#complete-submissions).
3. After a lost response, resend the same headers and body. Fetch the record again before the next edit.

```json
{
    "publishedRevision": "R6Y4J9yMRj8D",
    "parent": { "Reference": "Customer PO 7" },
    "children": {
        "orderLines01": [
            { "op": "change", "id": "existing0001", "values": { "Quantity": 3 } },
            { "op": "add", "values": { "Sku": "BLUE", "Quantity": 1 } },
            { "op": "remove", "id": "existing0002" }
        ]
    }
}
```

| Status | Cause                                                                          |
| ------ | ------------------------------------------------------------------------------ |
| `404`  | The record belongs to another account                                          |
| `409`  | Another published revision, or a committed key with a different payload        |
| `412`  | The record or a line changed                                                   |

Omitted fields and lines retain their values. The limits are 127 line operations per edit and 127 accessible lines per order. The server checks the stored status, membership, references, field rules and row rules in the transaction. A failed operation rolls back the entire edit. Owners can read permitted fields of records they cannot edit. Visitor `PUT` and `DELETE` are not available.

## Price an order

A form with an owner field and a child table of order lines can calculate prices. **Settings > Order pricing** sets the lines, the product reference, the quantity, the product price, the order discount and the tax rate.

The server calculates every amount with decimal arithmetic:

1. Line total: unit price times quantity.
2. Subtotal: sum of the line totals.
3. Discount: percentage of the subtotal.
4. Tax: percentage of the subtotal minus the discount.

Each amount is rounded half away from zero to the smallest unit of the currency before the next step.

- Quantities are whole numbers from 1 to the maximum per line.
- A product is refused if the customer cannot read it, if it has no price, or if its availability field is off.
- **Save amounts to fields** copies the amounts to fields of the order and its lines. Visitors cannot edit these fields. Other writers, such as the API, need a write rule to prevent changes.
- The visitor reviews the total before placing the order. If a price, a product or the policy changes before submission: nothing is saved and the visitor reviews the new total.

Each accepted order or edit stores a revision with its products, prices and totals. Catalog changes do not affect stored revisions. An edit recalculates every line at current prices.

For a custom client:

1. Send the submission envelope and headers without files to `POST /api/forms/{formId}/quote`. For an edit, use `POST /api/forms/{formId}/form/{recordId}/quote` with the `If-Match` tag. The response contains `quote`, `expiresAt` and the amounts under `order`.
2. Send the same envelope to the submission or edit route with the quote in `X-Order-Quote`. A `409` with `"quoteRequired": true` requires a new review of the total.
3. Read the accepted amounts from `order` in the response. A retry with the same key and quote returns the same receipt, also after a price change.

## Complete submissions

`POST /api/forms/{formId}/submissions` saves the parent, child rows and files of a local form in one request. Proxy tables do not support it.

`GET /api/forms/{formId}/schema` returns `form.publishedRevision` and `table.childTables[].componentId`. Use the exact field names from the schema. Omit parent references: the server assigns them.

```json
{
    "publishedRevision": "R6Y4J9yMRj8D",
    "parent": { "Reference": "A" },
    "children": { "orderLines01": [{ "Sku": "X" }, { "Sku": "Y" }] }
}
```

| Header            | Value                                                                                    |
| ----------------- | ---------------------------------------------------------------------------------------- |
| `Idempotency-Key` | A new UUID v4 per submission                                                             |
| `X-Form-Session`  | Public forms: a separate random UUID v4 for the lifetime of the visitor's form           |

Authenticated forms use the signed-in account and customer scope. Retain the headers and the payload for retries. The embed retains them while the page is open.

The body is JSON, or multipart with one text part `document` that contains the JSON. Each parent file is a part with the name of its field. Omit that field from the JSON.

| Limit          | Value                         |
| -------------- | ----------------------------- |
| Document       | 4 MiB                         |
| Files combined | 25 MiB, and the instance total |
| Child rows     | 127 across all blocks         |

| Response | Contents                                                                                          |
| -------- | ------------------------------------------------------------------------------------------------- |
| Success  | `success`, `receiptId`, `recordId`, `publishedRevision`                                           |
| `409`    | A committed key with a changed request, or an outdated revision. Reload the schema and review the answers |
| `422`    | A child row failed validation: `componentId`, zero-based `rowIndex`, `invalid`, `errors`          |

- After a lost response, resend the same request. The server checks authorization again and returns the original receipt.
- A failed submission stores no records, files or actions.
- A receipt does not grant access to the record. Receipts and retry key hashes are retained with the release history, also after form deletion.

Which route applies:

- A form with a file field requires this route. `POST /form` returns `409`.
- The embed uses this route for linked rows. Linked forms refuse separate parent and child writes.
- Other forms use `POST /form`, unless the schema contains `form.requiresSubmission`. The optional `X-Form-Revision` header with the rendered revision detects outdated answers.
- Forms published by a version without private storage or component IDs use the earlier two-step protocol until the next publication.

### Attachments

Attachments are private and are retained until their record is deleted. See [Form files](/docs/files#form-files) for storage. The schema contains `accept` and `maxBytes` per file field.

| Caller              | Download route                                                                                             |
| ------------------- | ---------------------------------------------------------------------------------------------------------- |
| Signed-in submitter | `GET /api/forms/{formId}/attachments/{attachmentId}`, while the form, record and field permit access       |
| Operator            | `GET /api/_admin/attachments/{attachmentId}`, with an admin session                                        |
| Public visitor      | None                                                                                                       |

### Workflow delivery

A submission queues the actions of the form once. A repeated submission returns its receipt and queues nothing. See [Runs](/docs/actions#runs) for retries, `Idempotency-Key` and uncertain deliveries.

## The hosted page

Every form has a server-rendered page at `/f/{formId}`, for links and search engines.

- **List**: the HTML contains the first page of rows and works without JavaScript. The embed replaces it after loading. The page contains the same columns as the JSON route. Custom renderers and row actions are JavaScript expressions and are omitted.
- **Submit form**: the HTML contains the heading and description.

## Styling

The embed has CSS variables such as `--baseport-accent` and `--baseport-border` on `.baseport-embed`. The script adds its styles once per page. Overrides need a higher specificity.

## Allowed sites

**Settings > Sites** contains the origins that may embed forms, such as `https://shop.example.com`. An empty list allows every origin.

The list sets the `embed` CORS policy and `frame-ancestors`. Browsers enforce both. The list is not access control.

## Rate limits

The limits apply per client and per form.

| Route                  | Per minute |
| ---------------------- | ---------- |
| Submit                 | 20         |
| Lookup                 | 10         |
| List and `/f/{formId}` | 60         |
| Schema                 | 60         |

**Most submissions per hour** (`config.hourlyLimit`, 1 to 100,000, off by default) limits accepted submissions of all visitors in the last hour. Further submissions return `429`. A retry with the same `Idempotency-Key` returns its receipt. Set the limit well above normal traffic: an attacker who reaches it blocks all visitors. Proxy tables do not support this limit.

Behind a reverse proxy, client addresses require [`TrustForwardedHeaders`](/docs/going-to-production#reverse-proxy).

## Editor API

The editor API requires an administrator session. All paths start with `/api/_admin/forms`. The form ID is fixed for the lifetime of a link or embed.

| Request                                            | Effect                                                                                                                       |
| -------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------- |
| `POST /drafts`                                     | Create an unpublished form from `tableId` and optional `kind`, `title` and `document`. Without a document, the layout is generated |
| `GET /{id}/draft`                                  | Read the saved draft, or the current definition if there is no draft                                                         |
| `PUT /{id}/draft`                                  | Replace the draft. Incomplete drafts are accepted                                                                            |
| `POST /{id}/preview`                               | Return a rendering schema for a document. Saves nothing and does not contact a proxy                                         |
| `POST /{id}/publish`                               | Validate the saved revision against the current tables and make it live atomically                                           |
| `POST /{id}/unpublish`                             | Close public routes and retain the draft                                                                                     |
| `DELETE /{id}?confirm=true`                        | Delete the form and its draft. Records, receipts, release history and audit entries are retained                             |
| `GET /{id}/releases?page=1&pageSize=25`            | List versions, newest first                                                                                                  |
| `GET /{id}/releases/{releaseId}`                   | Read the document of a version                                                                                               |
| `POST /{id}/releases/{releaseId}/restore`          | Copy a version to the draft. `?replaceDraft=true` confirms replacement of an existing draft                                  |
| `GET /{id}/approvals`                              | List the last 50 approval decisions                                                                                          |
| `POST /{id}/approvals`                             | Request a review                                                                                                             |
| `POST /{id}/approvals/{approvalId}/{decision}`     | `approve`, `reject` or `withdraw`, with an optional `reason`                                                                 |

Save and preview accept the `document` as JSON. The table and kind cannot change.

```json
{
    "version": 1,
    "title": "Contact us",
    "description": "",
    "actions": ["submit"],
    "isReadOnly": false,
    "layout": {
        "rows": [{ "t": "row", "cols": [{ "w": 12, "items": ["Email"] }] }]
    },
    "config": {}
}
```

### Revisions

Save, publish, unpublish, restore and approval requests require the latest editor `ETag`, including its quotes, in `If-Match`. Each successful change returns a new `ETag`.

| Status | Cause                                                                                                  |
| ------ | ------------------------------------------------------------------------------------------------------ |
| `400`  | `If-Match` is missing                                                                                  |
| `409`  | Publication without a required approval (`"approvalRequired": true`)                                   |
| `412`  | Outdated revision, or a contract that differs from the reviewed one. Reload the draft and merge edits  |
| `422`  | Publication or preview of an invalid definition. The previous public definition is unchanged           |

`DELETE /{id}` and the older `PATCH /{id}` route use the `ETag` of `GET /{id}`. `PATCH` returns `409` while a draft exists.

### Review data

Creation, draft reads and saves return `document`, `diagnostics`, `comparison`, `latestVersion` and `reviewHash`. `latestVersion` is `0` before the first publication. Publication accepts the reviewed hash in the optional `X-Form-Review` header.

- `comparison.previous`, `comparison.proposed` and `comparison.changes` contain the changes to fields, permissions, destinations and actions. Proxy destinations and action versions are compared by fingerprint. Credentials are not included.
- Each diagnostic has `code`, `componentId`, `path` and `message`. A `422` response contains `diagnostics` and `errors`.
- A release contains its version, release ID, published revision, publication metadata and the number of local submissions with receipts. Migrated releases can lack an author, publisher or date.

### Bindings

The server assigns stable component IDs and binds field names to field IDs. Retain the IDs when moving a row or editing its label. A field that is added to the table is not added to the form.

A field recreated with the same name has a new ID. `PUT /{id}/draft?rebind=true` accepts the proposed bindings in the draft. Restored versions without binding history also require review.

The server checks the contract during publication and submission. A missing dependency closes visitor access. Change or withdraw dependent forms before you remove a table, rename a bound field, change a proxy destination or operation, or change a bound create workflow.

In the public schema, `form.conditionInputs` maps each visibility expression to its field names. A lookup result field does not grant write access.

### Limits

| Limit                    | Value                                                                       |
| ------------------------ | --------------------------------------------------------------------------- |
| Request                  | 1 MiB                                                                       |
| Layout and configuration | 256 KiB of UTF-8 JSON, 8,192 values, 12 nesting levels, 256 entries per array |

Duplicate properties in the layout or configuration are rejected.
