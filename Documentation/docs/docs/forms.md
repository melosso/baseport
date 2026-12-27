---
title: Forms and embeds
description: "Public pages and script-tag embeds over a table"
---

# Forms and embeds

A form gives its audience access to selected operations on a table. Forms are managed under **Forms**, separately from tables, and served from `/api/forms/{formId}`.

The console generates an embed tag for each published form.

```html
<script src="https://baseport.example.com/embed.js?id=Kf3nQ8xR2vLm"></script>
```

The form renders at the tag's position.

## Drafts and publication

Under **Forms**, choose **New form**, a source table and a kind, then **Create draft**. The editor generates the initial fields once. Edits stay in the open page until you choose **Save draft** or press Ctrl+S. **Discard** restores the last saved draft. Saving never changes the live form. Choose **Test** to try the current design, including unsaved edits. Use fictitious answers because the server evaluates conditions with these values. The form's own button runs local checks and saves nothing. A form with custom buttons has a separate **Check answers** button. Uploads, live reference searches, redirects and submission are disabled. **Design** discards your sample answers and returns to editing.

Choose **Review**, or **Save and review** with unsaved edits, to check the audience, fields, actions and destinations. Confirm any access changes, then choose **Publish**. Under **Settings**, **Open live form** and **Copy live link** always refer to the published version. **Withdraw** closes visitor access without deleting records. To bring back an earlier version, choose **History**, **Inspect**, then **Restore to draft**. Confirm replacement and review the restored draft before publishing again.

If saving fails, keep the tab open and choose **Retry save**. If another editor saved first, use **Compare drafts** and copy any changes you need before choosing **Reload saved draft**. Reloading discards local edits.

The editor API requires an administrator session. All paths below start with `/api/_admin/forms`. Use the same form ID for the lifetime of a link or embed.

| Request                | Effect                                                                                                                                                                            |
| ---------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `POST /drafts`         | Create an unpublished form. Send `tableId`, an optional `kind` and `title`, and optionally a complete `document`. Omit the document to generate a starting layout from the table. |
| `GET /{id}/draft`      | Read the saved draft, or the current definition if there is no draft.                                                                                                             |
| `PUT /{id}/draft`      | Replace the draft with the edited document. Incomplete drafts can be saved.                                                                                                       |
| `POST /{id}/preview`   | Send the edited document to get a rendering schema without saving, submitting or contacting a proxy. The preview has no public form ID.                                           |
| `POST /{id}/publish`   | Validate the saved revision against the current tables and make it live atomically.                                                                                               |
| `POST /{id}/unpublish` | Close public routes immediately and keep the draft.                                                                                                                               |

Creation, draft reads and saves return `document`, `diagnostics`, `comparison`, `latestVersion`, `reviewHash` and an `ETag` response header. The latest version is zero before first publication. The console sends the reviewed hash in the optional `X-Form-Review` header on publication. If the proposed contract changed since review, the server returns 412 even when the editor ETag still matches. For a draft save or preview, send just the `document` as JSON. Keep the table and kind fixed.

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

Send the latest editor ETag, including its quotes, in `If-Match` on save, publish and unpublish. Retain the new ETag after each successful change. A missing header returns 400. A stale revision returns 412. Reload the draft and reconcile local edits before retrying. A failed publication returns 422 and leaves the previous public definition in place. For the older editor, read the ETag from `GET /{id}`. Send it in `If-Match` on `PATCH /{id}` and `DELETE /{id}?confirm=true`. PATCH returns 409 while an editor draft exists. Deletion requires explicit confirmation. It closes the form and removes its draft while retaining submitted records, receipts, release history and audit entries.

### Arrange fields

Choose **Add** to search for fields and components. Choosing a field already on the form takes you to it. Select a field on the canvas with a click, tap, Enter or Space to edit its label, help text, default or input rules. Drag a field to move it, or drag a new field from the list onto the form. Drop on the right edge of a field to place it beside that field. Right-click a field for the same actions, or use **Move** in its properties. Give paired fields a **Group title** and adjust their **Width**. **Undo** and **Redo** cover both field edits and settings. Open **Settings** and expand **Advanced layout** for multi-column rows. On a phone, **More** contains settings and device width.

### Add blocks

Choose **Add** and select a component. A new component is placed below the selected item. Select it on the canvas to edit, move or remove it.

| Component          | Purpose                                                           |
| ------------------ | ----------------------------------------------------------------- |
| Text               | A heading, instructions, or both                                  |
| Group              | Fields in a titled box                                            |
| Section            | Rows that share one condition                                     |
| Line items         | Rows saved in a list field of the same record                     |
| Linked records     | Rows saved in another table                                       |
| Calculated value   | A result based on the answers                                     |
| Button, Button bar | Submit, clear, cancel, validate, open a link or run an expression |

A field of type **Object** displays one input for each of its members. A member marked as required needs an answer once any member of the object has one. An object without members is left out of a new form, because a visitor would have to type JSON.

### Confirmation

Select the submit button on the canvas to change its **Button text** (`config.submitLabel`, up to 40 characters) and the **Message after sending** (`config.successMessage`, up to 500 characters). After a successful submission the visitor sees the message and **Send another response**. An address under **Settings > Advanced > Open another page** replaces the message.

### Conditions

To ask for details only when a visitor chooses **Other** for Country, put Details on its own line.

1. Select **Details** on the canvas and open **Conditions**.
2. Under **Show this field when**, choose **Country**. Under **Answer is**, choose **Other**.
3. Choose **Apply conditions**. To require an answer on that branch, turn on **Required when visible** in the field properties.
4. Choose **Test**. Select **Other**, enter details, then switch to **Belgium**. Details disappears. Return to **Other** to check that the input is empty.

Fields grouped together share their visibility rule. **Show this group when** lists the controlling fields. To remove the rule, choose **Always visible** and apply the change. To keep Status internal, remove it from the form and set its table default to Pending.

### Steps and review

Select the first field of a step and enter a **Step title** in Properties. Every row up to the next step stays together. You can also set the title on a top-level row under **Settings > Advanced**. Use **Move step up** or **Move step down** to move all its rows. Clear the title to remove the break. Rows before the first named step appear under **Your details**.

For example, start **Contact** at Name, **Delivery** at City and **Request details** at Details. Apply the Country condition above. Choose **Test** and try both answers. If every question in a step is hidden, the visitor skips it and the step count changes.

**Next** checks the current answers. **Back** keeps active answers, including repeated rows. On **Review answers**, choose **Edit** beside a step to correct it. An answer that becomes inactive disappears from the review and the submission. Passwords stay out of the summary. Only the final **Submit** or **Save changes** writes records. Closing the page loses unsent changes.

For API clients, a top-level layout row can carry `"step": {"id": "delivery0001", "title": "Delivery"}`. Use a title of 1–120 characters. Omit the ID when creating a step to let the server assign one. Keep the ID when moving or renaming the step. Apply `showIf` to individual rows. An older client can display the same version 1 rows on one page. The server validates every active answer together even when a client skips navigation.

### Repeated rows

Use **Line items** for an array with named columns on the parent. The array field's maximum sets the row limit, with a default of 1,000. Use **Linked records** for rows in another table. The schema's `table.maxChildOperations` gives the combined limit for linked row changes in one submission. Use **Section title** under **Settings > Advanced** to change the heading without changing the field or table binding. A subtotal such as `SUM(Items, 'Quantity')` appears on review. Treat displayed totals as guidance.

### Field settings

The editor stores overrides by field name in `layout.fieldSettings`. A field can have `label`, `helpText`, `defaultValue`, `required`, `readOnly` and, for references, `referenceLabel`. For example, a reference can display a product code while another reference to the same table displays the product name. Labels must be readable without a field rule. Choose lookup results and list columns separately.

Table requirements and read-only rules still apply. A form can require an otherwise optional input while it is visible. A field required by the table must stay visible on a submission form unless the server supplies its value. A required read-only field needs a default. Use table defaults for fields outside the layout. Form defaults are public and belong only on ordinary, unconditional inputs. The server ignores submitted values for removed or read-only fields.

### Review before publication

The server assigns stable component IDs and binds public field names to field IDs. Keep the IDs when moving a row or editing its label. Legacy matrices and implicit child columns are converted once. Adding a table field leaves the visitor's selection unchanged. An older linked form keeps its two-step submission protocol until publication.

Inspect `comparison.previous` and `comparison.proposed` on the saved draft. `comparison.changes` identifies changes to fields, permissions, destinations and actions. Credentials remain on the configured connection. Proxy destinations and action versions are compared using fingerprints. The server rechecks the contract during publication and submission. A missing dependency closes visitor access. Withdraw or change dependent forms before removing a table, renaming a bound field, changing a proxy destination or changing a bound create workflow.

Each diagnostic includes `code`, `componentId`, `path` and `message`. A field recreated with the same name has a new ID. Review the proposed mapping before sending `PUT /{id}/draft?rebind=true` with the current ETag to accept new bindings. This only saves a draft. Restored versions with no reliable binding history also require review. Publication and preview return 422 with `diagnostics` and the existing `errors` array for invalid definitions.

The admin request limit is 1 MiB. Layout and configuration together allow 256 KiB of UTF-8 JSON, 8,192 values, 12 levels of nesting and 256 entries per array. Duplicate properties in layout or configuration are rejected.

Public submissions accept editable fields in the published layout. The server applies defaults and checks dependencies before it evaluates each visibility condition. A missing, blank or inactive answer cannot satisfy a condition, including a comparison using `!==`. A lookup result field alone does not grant write access.

The schema exposes `form.conditionInputs`, which maps each visibility expression to the field names it references. In the layout, `showIf` controls visibility and `layout.fieldSettings.Details.required` requires Details on the active branch. Use explicit references such as `data.Country`. Cycles and dynamic lookups such as `data[data.Key]` prevent publication.

On create the server discards answers to inactive questions. On edit it preserves stored values and rejects attempts to write an inactive question. When a required question becomes visible again, provide a fresh answer. A previously hidden answer cannot satisfy the new requirement.

### Release approval

Turn on **Release approval** under **Settings > Host** to have a second admin approve every form version. At least two admins must be enabled. The API refuses the setting without them, refuses a review request that no other admin can decide, and refuses an admin who deletes their own account when fewer than two would remain. `baseport accounts demote` does not check this.

1. Save the draft, select **Review** and then **Request approval**.
2. Another admin opens the form, selects **Review** and approves or rejects the draft. The requester and the last editor of the draft cannot approve it.
3. Publish the approved draft.

An approval applies to one exact draft. Any edit, changed binding, changed workflow or changed destination cancels it. It also stops counting when the reviewer is disabled or no longer an admin. The API routes enforce the same policy, including the older create and update routes. **Withdraw** never needs approval.

Every admin can change the policy. The audit log records each change.

For API clients, `POST /{id}/approvals` requests a review. `POST /{id}/approvals/{approvalId}/approve`, `/reject` and `/withdraw` decide it, with an optional `reason`. All four require `If-Match`. `GET /{id}/approvals` lists the last 50 decisions. A publication without approval returns 409 with `"approvalRequired": true`.

### Release history

Use `GET /{id}/releases?page=1&pageSize=25` for the newest versions first. Each row includes a version, release ID, published revision, publication metadata and the number of committed local submissions with receipts for that revision. Each new flat submission counts once. An identical retry of a complete submission reuses its receipt. Older flat submissions and remote calls have no local receipt. Older migrated releases may lack an author, publisher or publication date. Read the stored document with `GET /{id}/releases/{releaseId}`.

To recover a previous version, fetch the current editor ETag and send it in `If-Match` on `POST /{id}/releases/{releaseId}/restore`. If a draft exists, review it first. Add `?replaceDraft=true` to confirm replacement. Check the returned diagnostics against the current schema. Visitors keep seeing the live version until you publish. Publishing creates another release at the same link.

## Kinds

A form has one of two kinds, fixed at creation:

- **form** supports `submit`, `lookup`, `view` and `update`. Enable each action explicitly.
- **list**: a paged, searchable table over the configured columns.

The editor shows list and lookup settings beside the preview. On a phone, the same settings are under **Settings**.

List columns and lookup results show the label of a referenced record if the visitor may read that record. Otherwise they show its ID. A form published by an older version shows IDs until you publish it again.

**Read only** renders values instead of inputs and refuses writes. An unpublished form returns `404`.

## Who can use a form

Choose **Public** or **Sign-in required** in the editor before publishing. For example, a form restricted to signed-in users has this setting in its document.

```json
{
    "config": { "audience": "authenticated" }
}
```

- `public` runs without a user, role or customer scope. This is the default when the setting is absent, including on existing forms. Even an operator visiting a public form acts as a visitor.
- `authenticated` requires public authentication to be enabled and a current user session. Send the user access token as a Bearer token or use a same-origin session cookie. Anonymous accounts, disabled accounts, expired or revoked sessions, accounts requiring a password change and static API keys do not qualify. The script embed uses same-origin cookies. A visitor without a session can follow the sign-in link to the hosted form. Keep tokens out of URLs.

The audience applies to the whole form, including the hosted page, schema, references and child requests. Use separate forms for public intake and private lookup. A protected form returns 404 to an unauthenticated caller. Once you set an audience, include it in subsequent edits. Explicitly select `public` to reopen a protected form.

**Only in apps** removes the standalone link. Set `distribution` to `apps` on the draft document and publish it. The hosted page, the embed and `/api/forms/{formId}` then return 404, and the form is available only inside [apps](./apps.md) that use it. It requires sign-in. An update without `distribution` keeps the current setting. To reopen the link, select another audience and publish again.

Table and field rules still apply. The server filters rows before lookup and paging, hides restricted values, checks submitted references and enforces customer scope on writes. A scoped table requires an authenticated form. If a form stops working after an upgrade, check the audience, access rules and proxy method before republishing.

## Action methods

Publishing a form leaves the records API and account token permissions unchanged. Under `/api/forms/{formId}`, submit uses `POST /form`, lookup uses `GET /form`, and list uses `GET /list`. A combined form accepts both methods on `/form`. Configured child routes follow the parent action. Reference search requires an editable input on a form with submit or update enabled.

A proxy must have a GET operation for lookup or list and a POST, PUT or PATCH target for submission. PUT and PATCH proxy targets require an authenticated audience. The upstream service receives the configured proxy credential. The visitor still submits with POST. A proxy's PATCH setting gives visitors no direct editing permission. Change or withdraw dependent forms before removing a required operation.

## Linked records

A **Linked records** block lists rows of another table whose reference field points at this form's table, such as the lines of an order. The block names the child table, the reference field and the columns to show.

| Action | Behavior                                                                                             |
| ------ | ---------------------------------------------------------------------------------------------------- |
| Submit | The embed saves the parent, child rows and attachments together in one local transaction             |
| Lookup | The found record's existing rows are listed below it, ordered by the block's first column, read-only |

Lookup reads rows from `GET /api/forms/{formId}/child/{tableId}?refId={recordId}`. Send the lookup response's `childToken` in the `X-Form-Parent` header. The embed sends it automatically. The proof expires after ten minutes and applies only to that parent, caller, form revision and HTTP method. A lookup token cannot add rows. Password fields are never returned.

Set **Fewest rows** and **Most rows** to limit how many rows one submission or edited record may have. `1` and `1` require exactly one row.

### Reuse a form for the rows

Several forms can share one row form, such as an affected asset on both a ticket and an equipment request.

1. Create a form on the child table. Leave out the reference field.
2. Under **Settings**, set **Audience** to **Only in apps** and **Submitted** to the parent table, then publish.
3. In the other form, add a **Linked records** block and select the form under **Row form**.

The visitor adds and edits each row in a dialog with the labels, help, defaults, requirements and conditions of the row form. Nothing is stored until the containing form is submitted. The containing form and its rows are saved together or not at all.

The containing form stays on the selected version. When a newer version exists, the block offers **Use version N**. Withdrawing the row form closes every form that contains it. Publishing it again does not reopen them: select the new version and publish.

A row form supports only the submit action. It cannot have steps, buttons, files, a redirect, an owner, pricing or rows of its own. The containing form requires sign-in.

## View and edit your own records

For a local table, choose **Sign-in required** and **View own records**. Choose a text field for the owner. Enable **Edit own records** to accept changes. To restrict editing to pending orders, select a separate text or select field for the status, give it a table default of `Pending` and enter `Pending` under **Editable statuses**. Leave the status field unset to allow any status. Keep owner, scope and status out of the layout. The server stamps the signed-in account and customer scope on creation. Existing records need a matching owner before they become visible.

For example, include these properties in the editor document.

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

Open `/f/{formId}?record={recordId}` or follow **Open record** after a submission or successful lookup. Sign-in returns to that hosted path. Password sign-in from the same origin uses `POST /api/auth/v1/login?form={formId}&record={recordId}` and returns a relative `returnTo` path with HTTP-only session cookies. The ordinary login endpoint continues to return tokens.

1. Fetch `GET /api/forms/{formId}/form/{recordId}` with the signed-in session. The response includes `recordId`, `publishedRevision`, `canUpdate`, permitted `parent` values and `children` grouped by component ID. Each line contains `id` and `data`. Keep the quoted `ETag` response header.
2. If `canUpdate` is true, send `PATCH` to the same URL with `If-Match` set to that exact tag and a new UUID v4 in `Idempotency-Key`. Include only changes. To replace a private attachment, send the document and file as multipart parts using the same format as a complete submission.
3. Reuse the same headers and body after a lost response. Fetch the record again before the next edit. A changed record or line returns 412. A different published revision or reuse of a committed key with a different payload returns 409. Review current data before retrying.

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

Omitted fields and lines keep their values. Use at most 127 line operations and keep at most 127 accessible lines across the order. The server checks the stored status, membership, references, field and row rules again in the transaction. A failed operation rolls back the entire edit. Ineligible owners can still read permitted fields. Other accounts receive 404. Visitor PUT and DELETE remain closed.

## Price an order

A form with an owner field and a child table of order lines can calculate prices. Open **Settings** in the form editor and choose the lines under **Order pricing**. Select the product reference, the quantity and the product price. Then set the order discount and tax rate.

The server calculates every amount with decimal arithmetic:

1. Each line total is the unit price times the quantity.
2. The subtotal is the sum of the line totals.
3. The discount is a percentage of the subtotal.
4. The tax is a percentage of the subtotal minus the discount.

Each amount is rounded half away from zero to the smallest unit of the currency before the next step.

- Quantities are whole numbers from 1 to the maximum per line.
- A product is refused when the customer cannot read it, when it has no price, or when its availability field is off.
- **Save amounts to fields** copies the amounts to fields of the order and its lines. Visitors cannot edit these fields. Other writers, such as the API, can, so add a write rule if they must not.

The visitor reviews the total before placing the order. If a price, product or the policy changes in the meantime, nothing is saved and the visitor reviews the new total.

Each accepted order or edit stores a revision with its products, prices and totals. Later catalog changes do not affect it. An edit recalculates every line at current prices and creates the next revision.

For a custom client:

1. Send the submission envelope and headers without files to `POST /api/forms/{formId}/quote`. For an edit, use `POST /api/forms/{formId}/form/{recordId}/quote` with the `If-Match` tag. The response contains `quote`, `expiresAt` and the amounts under `order`.
2. Send the same envelope to the submission or edit route with the quote in `X-Order-Quote`. A 409 response with `"quoteRequired": true` means the total must be reviewed again.
3. Read the accepted amounts from `order` in the response. A retry with the same key and quote returns the same receipt, even after a price change.

## Complete submissions

For a local form, read `GET /api/forms/{formId}/schema` and use `form.publishedRevision` and each `table.childTables[].componentId`. Send one `POST /api/forms/{formId}/submissions`. Use the exact field names from the schema. Omit parent references. The server assigns them.

```json
{
    "publishedRevision": "R6Y4J9yMRj8D",
    "parent": { "Reference": "A" },
    "children": { "orderLines01": [{ "Sku": "X" }, { "Sku": "Y" }] }
}
```

Generate a fresh UUID v4 for the `Idempotency-Key` header per submission. Public forms also require a separate random UUID v4 in `X-Form-Session` for the lifetime of the visitor's form. Authenticated forms use the signed-in account and customer scope. Keep these values and the original payload for retries. The embed keeps them while the page remains open.

Send JSON or multipart with one text part named `document` containing the same JSON. Attach each parent file in a part named after its field. Omit that field from the JSON. The document limit is 4 MiB, the combined file limit is 25 MiB, and the maximum is 127 child rows across all blocks. The instance upload quota also applies.

- A successful response contains `success`, `receiptId`, `recordId` and `publishedRevision`. If the response is lost, resend the same request. The server checks authorization again and returns the original receipt. The receipt grants no record access. Receipts and retry key hashes are retained with release history, even after form deletion. Deleting a form closes its submission route.
- A child validation failure returns 422 with `componentId`, zero-based `rowIndex`, `invalid` and `errors`. Correct the inputs and resubmit. Failed submissions leave no records, files or pending actions.
- A changed request using a committed key returns 409. A stale published revision also returns 409. Reload the schema and review answers before starting a new submission.

A published form with a file field uses this endpoint; `POST /form` answers 409 for it. Forms published before private storage existed keep their earlier behavior until the next publication.

Attachments are private and are kept until their record is deleted. They are stored in the database or in a private bucket, see [Form files](/docs/files#form-files). The schema gives `accept` and `maxBytes` per file field. A signed-in submitter can use `GET /api/forms/{formId}/attachments/{attachmentId}` while the form, record and field permit access. Public visitors cannot download attachments. Operators can use `GET /api/_admin/attachments/{attachmentId}` with an admin session.

The current embed uses complete submissions for linked rows. Newly saved linked forms reject separate parent and child writes. Older snapshots without component IDs still accept the original two-step protocol with a submission proof. Flat forms retain `POST /form` unless the schema specifies `form.requiresSubmission` for private files. Send the rendered revision in `X-Form-Revision` to detect stale answers. Older flat clients can omit the header. Proxy tables do not support complete submissions.

### Workflow delivery

The worker resumes at the first unfinished step. Each local record update commits with its checkpoint. If an action definition changes while a run is queued, review the run before retrying.

For HTTP writes, enable **Receiver supports retries with Idempotency-Key** only when the receiving service guarantees deduplication. The step setting is `"supportsIdempotency": true`. Baseport sends a stable key for that run and step, even after restart. A changed request body stops the retry. Without this contract an interrupted or unsuccessful HTTP write stays `uncertain`. Check the receiver before taking further action. Repeating the order submission returns its receipt and does not enqueue a second run.

## The hosted page

Every form also has a server-rendered page at `/f/{formId}`, for links and search engines:

```
https://baseport.example.com/f/Kf3nQ8xR2vLm
```

For a list, the HTML contains the first page of rows and works without JavaScript. The embed replaces it with the interactive version once loaded.

The server-rendered page uses the same column projection as the JSON route. Custom renderers and row actions are JavaScript expressions and are omitted.

For a submit form, the page contains the heading and description only.

## Styling

The embed exposes CSS variables such as `--baseport-accent` and `--baseport-border` on `.baseport-embed`. Update existing theme overrides to use this prefix. The script adds styles once per page, so overrides need higher specificity.

## Allowed sites

**Settings > Sites** lists the origins allowed to embed forms. Choose **Add site** and enter a scheme and domain, such as `https://shop.example.com`.

An empty list allows every origin. The list drives the `embed` CORS policy and `frame-ancestors`, so browsers block embeds from other origins. It is a browser policy, not access control.

## Rate limits

Public form routes are rate limited per client and per form.

| Route                  | Per minute |
| ---------------------- | ---------- |
| Submit                 | 20         |
| Lookup                 | 10         |
| List and `/f/{formId}` | 60         |
| Schema                 | 60         |

**Most submissions per hour** (`config.hourlyLimit`, 1 to 100,000, off by default) is a limit for the whole form. It counts accepted submissions from all visitors in the last hour. Further submissions return 429 until older ones pass the hour. A retry with the same `Idempotency-Key` still returns its receipt. Choose a limit well above normal traffic: an attacker who reaches it also stops real visitors. A proxy table does not support this limit.

Behind a reverse proxy, `Baseport__TrustForwardedHeaders=true` is required; without it every visitor shares one budget. See [Going to production](/docs/going-to-production).
