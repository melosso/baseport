---
title: Apps
description: "Screens, forms and lists combined into one app for signed-in people"
---

# Apps

An app combines published forms and lists into screens with a shared menu. The address is `/portal/{appId}`. Apps are managed under **Apps** in the console.

Members sign in with an [end-user account](/docs/authentication#end-user-accounts). This requires **Public authentication**.

## Create an app

**New app** asks for a title and a starting point.

| Start from      | Result                                                                                   |
| --------------- | ---------------------------------------------------------------------------------------- |
| An empty screen | One screen with a heading                                                                |
| A table         | A list screen and a screen to create records                                             |
| A table, owner  | The same, plus a details screen. Members have access to the records that they created    |

A table start uses existing published forms if they fit and creates drafts for the others, with the audience **Only in apps**. Publish the drafts, then select **More > Use latest form versions**. The owner is an [owner field](/docs/forms#view-and-edit-your-own-records).

## Screens and components

| Component    | Settings                                                                                    |
| ------------ | ------------------------------------------------------------------------------------------- |
| Heading      | Text                                                                                        |
| Text         | Up to 4,000 characters, with line breaks                                                    |
| Button       | Label, and the screen it opens or the action it runs                                        |
| Form or list | A published form that requires sign-in, the operations allowed here, and the screen to open |

A screen has one or two columns. On narrow screens, the left column is above the right column. A screen outside the menu is available from a list, a button or a saved form.

A list can open a screen for the selected record. **Back** returns to the same search and page.

## Forms in a dialog

**Open** on a form sets its position.

| Open                 | Result                                                                                         |
| -------------------- | ---------------------------------------------------------------------------------------------- |
| On the screen        | The form is part of the screen                                                                 |
| From a button        | A button opens the form, such as **Request leave**                                             |
| From a row of a list | Every row of a list on the same screen gets a button, such as **Give feedback** in a directory |

A form in a dialog creates records and does not save other answers on the screen. After saving, lists on the screen reload with the same search and page. Cancel, Escape and the browser's Back button close the dialog without saving.

A form that opens from a row requires a reference field to the table of the list, without a condition. **Selected row fills** sets the field. Members cannot change the selected row.

To save rows together with a form, see [Reuse a form for the rows](/docs/forms#reuse-a-form-for-the-rows).

## Appearance

**More > App settings** sets the title, accent color, font and spacing for all screens.

| Limit                 | Value |
| --------------------- | ----- |
| Screens per app       | 50    |
| Components per screen | 50    |

## Members

**Members** contains the accounts with access to the app and their screens. Changes apply to the next request without publication. Existing members have no access to a new screen until it is selected for them. Console administrators also require membership.

## Publish

**Save** stores the draft. **Publish** makes the saved draft live. An open form of the previous version must be reloaded before it can be submitted.

The app uses the form versions it was published with. To use a newer form version, select it and publish the app.

| Action               | Effect on the app                                                                            |
| -------------------- | -------------------------------------------------------------------------------------------- |
| Publish a form again | None                                                                                         |
| Withdraw a form      | The form closes in every app. Publishing it again does not reopen it: select the new version |
| Withdraw the app     | All screens close. The draft, members and history are retained                               |
| Restore a version    | Replaces the draft. Publish to make it live                                                  |
| Delete the app       | Removes the app, its history and its members. Forms and records are retained                 |

Changing or deleting a table field is refused if a live app uses a form version that depends on it.

## Run an action from a row

1. Publish an action that starts from a button and uses the table of the list.
2. Add a button to the screen that contains the list.
3. Under **When pressed**, select the list and the action.

Every row of the list has the button. The server accepts it for rows in the member's own list. The action runs in the [background](/docs/actions#runs).

## Requests

**Requests** is in the menu of reviewers and requesters. The step [Ask for a decision](/docs/actions#ask-for-a-decision) creates the requests.

| Section         | Contents                                                                                                       |
| --------------- | -------------------------------------------------------------------------------------------------------------- |
| **To review**   | Requests that wait for the member's decision                                                                   |
| **My requests** | The member's own requests and their status. **Correct request** opens a returned request, if the app has a screen to edit it |

## Access

Every request checks the session, the membership, the screen, the published version and the allowed operations. A missing session returns `401` from the API and opens the sign-in page in the browser. An unknown, withdrawn or unshared app or screen returns `404`.

A form with another [audience](/docs/forms#who-can-use-a-form) than **Only in apps** is also available at its own address. Withdrawing the form closes both.

A form that opens from a row requires proof of the selection. Request it with `POST …/placements/{placementId}/context` and the body `{"source": "<list placement>", "record": "<record ID>"}`. Send the returned `token` as `X-Portal-Context` with the submission within five minutes. The server checks that the row is in the list. The stored reference is the selected row, regardless of the submitted value.

| Response | Cause                                                             |
| -------- | ----------------------------------------------------------------- |
| `404`    | The row is not in the list, or the member cannot read it          |
| `409`    | The proof is missing, expired or belongs to another account       |
