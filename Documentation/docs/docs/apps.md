---
title: Apps
description: "Screens, forms and lists combined into one app for signed-in people"
---

# Apps

An app combines published forms and lists into screens with a shared menu. Members open it at `/portal/{appId}`. Apps are managed under **Apps** in the console.

Apps require **public authentication** (Settings > Authentication), because every member signs in with an end-user account.

## Create an app

**New app** asks for a title and a starting point.

| Start from      | Result                                                                                   |
| --------------- | ---------------------------------------------------------------------------------------- |
| An empty screen | One screen with a heading                                                                |
| A table         | A list screen and a screen to create records                                             |
| A table, owner  | The same, plus a details screen. Members see and edit only the records that they created |

Starting from a table reuses published forms that fit and creates drafts for the others. The new drafts are only available in apps. Publish those drafts, then select **More > Use latest form versions**.

The owner field is a text field on the table. The server stores the account ID in it.

## Screens and components

| Component    | Settings                                                                                    |
| ------------ | ------------------------------------------------------------------------------------------- |
| Heading      | Text                                                                                        |
| Text         | Up to 4,000 characters, line breaks are kept                                                |
| Button       | Label, and the screen it opens or the action it runs                                        |
| Form or list | A published form that requires sign-in, the operations allowed here, and the screen to open |

A screen has one or two columns. Two columns stack on narrow screens, left column first. A screen that is not in the menu remains reachable from a list, a button or a saved form.

A list can open a screen that shows the selected record. **Back** returns to the same search and page.

## Forms in a dialog

**Open** on a form decides where it appears.

| Open                 | Result                                                                                         |
| -------------------- | ---------------------------------------------------------------------------------------------- |
| On the screen        | The form is part of the screen                                                                 |
| From a button        | A button opens the form, such as **Request leave**                                             |
| From a row of a list | Every row of a list on the same screen gets a button, such as **Give feedback** in a directory |

A form in a dialog only creates records. It saves separately: other answers on the screen stay unsaved. Lists on the screen reload after saving and keep their search and page. Cancel, Escape and the browser's Back button close the dialog without saving.

A form that opens from a row needs a reference field to the table of the list, without a condition. Select it under **Selected row fills**. Visitors see the selected row but cannot change it.

To save rows together with a form instead, [reuse a form for the rows](forms.md#reuse-a-form-for-the-rows).

## Appearance

**More > App settings** sets the title, accent color, font and spacing for all screens.

| Limit                 | Value |
| --------------------- | ----- |
| Screens per app       | 50    |
| Components per screen | 50    |

## Members

An account sees an app only after it is added under **Members**. Each member has access to chosen screens. Changes apply to the next request and do not need publication. A new screen is not shared with existing members until you select it for them.

A console administrator is not a member automatically.

## Publish

**Save** stores the draft. **Publish** makes the saved draft live. Members who have a form open in the previous version are asked to reload before they can submit.

Each form or list keeps the version that the app was published with. A newer form version is used only after you select it and publish the app again.

| Action               | Effect on the app                                                                            |
| -------------------- | -------------------------------------------------------------------------------------------- |
| Publish a form again | None until the app selects the new version                                                   |
| Withdraw a form      | The form closes in every app. Publishing it again does not reopen it: select the new version |
| Withdraw the app     | All screens close. The draft, members and history remain                                     |
| Restore a version    | Replaces the draft. Publish to make it live                                                  |
| Delete the app       | Removes the app, its history and its members. Forms and records remain                       |

Changing or deleting a table field is refused while a live app uses a form version that depends on it.

## Run an action from a row

1. Publish an action that starts from a button and uses the table of the list.
2. Add a button to the screen that contains the list.
3. Under **When pressed**, choose the list. Then choose the action.

Every row of the list gets the button. Somebody can press it only for rows that their list shows. The action runs in the background, usually within 30 seconds.

## Requests

Members who review or made a request see **Requests** in the menu. **To review** lists what waits for their decision. **My requests** shows the state of their own requests, with **Correct request** when one was returned and the app has a screen to edit it. Set up reviews with the step [Ask for a decision](actions.md#ask-for-a-decision).

## Access

Every request checks the session, the membership, the screen, the published version and the allowed operations. A missing session returns `401` from the API and opens the sign-in page in the browser. An unknown, withdrawn or unshared app or screen returns `404`.

A form with the audience **Only in apps** has no address of its own. A form with another audience also remains available there. Withdraw the form to close both.

A form that opens from a row needs proof of the selection. Request it with `POST …/placements/{placementId}/context` and the body `{"source": "<list placement>", "record": "<record ID>"}`. Send the returned `token` as `X-Portal-Context` with the submission within five minutes. The server checks that the row is still in the list and stores it, whatever the submission contains.

| Response | Cause                                                             |
| -------- | ----------------------------------------------------------------- |
| `404`    | The row is not in the list, or is no longer visible to the member |
| `409`    | The proof is missing, expired or belongs to another account       |
