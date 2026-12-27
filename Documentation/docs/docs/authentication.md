---
title: Authentication
description: "API tokens, end user accounts, single sign-on, two-factor and anonymous accounts"
---

# Authentication

Two credential types authenticate the `/api/v1` routes:

| Credential    | Lifetime              | Issued by                | Typical caller           |
| ------------- | --------------------- | ------------------------ | ------------------------ |
| **API token** | Until its expiry date | An operator, per account | Server-side integrations |
| **JWT**       | Short, refreshable    | A sign-in                | Application users        |

```http
Authorization: Bearer <token or jwt>
```

## API tokens

Tokens are generated on an account under **Authentication**, with an expiry date. The token is displayed once. Baseport stores its hash.

If **API enabled** is off on the account, the token returns `401`. A disabled account cannot sign in and its token is refused.

## End user accounts

Application users sign in at `/auth` or through `/api/auth/v1`. Both require **Public authentication** in Settings. Self-registration is a separate switch.

```bash
curl -X POST http://localhost:5000/api/auth/v1/login \
  -H 'Content-Type: application/json' \
  -d '{"email_or_username":"ada","password":"..."}'
```

```json
{ "auth_token": "eyJ...", "refresh_token": "...", "expires_at": 1755680000 }
```

| Route                               | Action                                     |
| ----------------------------------- | ------------------------------------------ |
| `POST /api/auth/v1/register`        | Sign up, when registration is open         |
| `POST /api/auth/v1/login`           | Exchange credentials for a token pair      |
| `POST /api/auth/v1/anonymous`       | Create an anonymous account, when enabled  |
| `POST /api/auth/v1/refresh`         | Mint a new auth token from a refresh token |
| `POST /api/auth/v1/logout`          | Revoke a refresh token                     |
| `GET /api/auth/v1/status`           | The calling account                        |
| `POST /api/auth/v1/change_password` | Change the caller's password               |
| `DELETE /api/auth/v1/delete`        | Delete the caller's account                |
| `GET /api/auth/v1/jwks.json`        | Public signing key                         |

`change_password`, `delete` and `status` require an end-user JWT.

| Status | Cause                                                                                   |
| ------ | --------------------------------------------------------------------------------------- |
| `400`  | Malformed JSON or an unknown body member                                                |
| `401`  | Wrong credentials, invalid refresh token, or authenticator code required (`totp: true`) |
| `403`  | Registration closed, or wrong current password on `change_password`                     |
| `409`  | Username or email already registered                                                    |
| `413`  | Body over 16 KB                                                                         |
| `422`  | Username, email or password rejected by policy                                          |

Errors are [problem documents](/docs/api#errors).

The role is read from the account on every request, not from the token. A demotion applies to the next request.

Five failed sign-ins lock the account for five minutes, per account and client address.

## Anonymous accounts

If **Anonymous accounts** is on, `POST /api/auth/v1/anonymous` returns a token pair for a new account without credentials. Records created with that token belong to the anonymous account.

A registration request with that token **converts** the account. The account retains its records. All its sessions are revoked.

The `anonymous-cleanup` job deletes anonymous accounts without an active session after the retention period.

## Single sign-on

OpenID Connect providers are configured under **Settings > Authentication > Single sign-on**. Any provider with a discovery document is supported, including Authelia, Authentik and Pocket ID.

Redirect URL to register at the provider:

```
https://baseport.example.com/api/auth/oidc/{key}/callback
```

The discovery document is fetched and validated on save. The flow uses PKCE and a nonce, binds the `state` to the browser with a cookie, and verifies the `id_token` against the provider's JWKS.

Your provider can run on a private network. If it sends Baseport to a different private address, turn on **Allow private targets** first.

The token address must use https to keep your client secret safe, unless the provider runs on the same machine. Redirects are not followed.

Each provider is available on the console sign-in (`/_/auth`), the application sign-in (`/auth`), or both. An enabled provider without a sign-in page is refused on save.

Accounts are matched on the provider's subject id. The first sign-in links an existing account by exact username or by an email address that the provider marks as verified. **Create accounts on first sign-in** creates unknown users with the `user` role. A sign-in through a provider removes an unused one-time password from the account.

::: warning
Admin accounts are never linked automatically.
:::

**Link my account** (**Settings > Authentication > Single sign-on**) links the signed-in admin account after a password confirmation. Linking revokes every other session on the account.

For other accounts, use [`baseport accounts link`](/docs/command-line#accounts). The log contains the subject id of a refused sign-in.

## Two-factor sign-in

Admin accounts can require an authenticator code after the password.

1. Open the account menu in the sidebar and select **Two-factor**.
2. Add the key or `otpauth://` link to an authenticator app.
3. Confirm with a code. Every other session on the account is revoked.

| Sign-in                           | Code field  |
| --------------------------------- | ----------- |
| Console, `POST /api/auth/login`   | `code`      |
| Public, `POST /api/auth/v1/login` | `totp_code` |

A `401` with `"totp": true` means that the password is correct and the code is missing or invalid. Each code is accepted once. An invalid code counts toward the lockout. One-time codes and single sign-on do not require a code.

Disabling requires the password and a current code. For a lost device, use [`baseport accounts totp-reset`](/docs/command-line#accounts).

## CLI-only operations

The console cannot promote an account to admin, and cannot demote, disable or delete an admin or set its password. These operations could let one operator take over another account. They require shell access: see [Accounts](/docs/command-line#accounts).
