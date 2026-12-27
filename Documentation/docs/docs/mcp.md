---
title: MCP and agent skill
description: "Give AI agents access to published tables and buckets through the Model Context Protocol"
---

# MCP and agent skill

Baseport includes a [Model Context Protocol](https://modelcontextprotocol.io) (MCP) server. An AI agent can use it to read and change published tables and buckets. The server is off by default.

## Enabling

Set `BASEPORT_MCP_ENABLED=true` in [`.env`](/docs/configuration#env) and restart. The endpoint is `/api/mcp`. It uses the Streamable HTTP transport without sessions.

## Connecting

The client sends an account's API token or a user JWT as a bearer token. For Claude Code:

```bash
claude mcp add --transport http baseport https://baseport.example.com/api/mcp --header "Authorization: Bearer $TOKEN"
```

Create a separate `consumer` account for each agent, with an expiry date on its token. A token with only `GET` cannot change data. [Access rules](/docs/access-rules) limit the rows.

## Tools

| Tool              | Method                | Effect                                                       |
| ----------------- | --------------------- | ------------------------------------------------------------ |
| `list_tables`     | any                   | Published tables and the methods this token may use          |
| `describe_table`  | any                   | JSON Schema, documentation and linked tables                 |
| `list_records`    | `GET`                 | Search, filter, sort and page                                |
| `get_record`      | `GET`                 | One record and its `etag`                                    |
| `create_record`   | `POST`                | Create                                                       |
| `update_record`   | `PATCH`               | Change the given fields, with an optional `etag`             |
| `replace_record`  | `PUT`                 | Replace the record, with an optional `etag`                  |
| `delete_record`   | `DELETE`              | Delete, with an optional `etag`                              |
| `run_transaction` | `POST`                | Up to 128 creates, updates and deletes, atomic by default    |
| `list_buckets`    | any                   | Buckets, limits and the methods this token may use           |
| `upload_file`     | `POST`                | Store a file of up to 2.9 MB                                 |
| `get_file`        | `GET`                 | Read a file of up to 1 MB                                    |
| `delete_file`     | `DELETE`              | Delete a file                                                |

Each record and file tool calls the matching [REST route](/docs/api). Method switches, access rules, validation and errors are those of the route.

- [Proxy tables](/docs/proxy-tables) are excluded.
- If **OpenAPI document** is off in Settings: `list_tables`, `describe_table` and `list_buckets` refuse user JWTs and accept API tokens.
- Table definitions, forms, accounts, settings and SQL have no tools. They require a console session.
- The audit log contains writes with their method, path and status. It does not contain reads.

## Limits

| Limit              | Value                      |
| ------------------ | -------------------------- |
| Requests           | 120 per minute per client  |
| Request body       | 4 MB                       |
| Time per request   | 10 minutes                 |

## Untrusted text

::: warning
Records can contain visitor text with instructions for the agent. The server tells agents to ignore them. A model can follow them regardless. Restrict the token to the required methods and rows, and require approval in the client before a write.
:::

## Agent skill

The skill contains instructions for the tools and the REST API: paging, bulk changes, version checks and errors. The server publishes it as the resource `skill://baseport/SKILL.md` and in the experimental `skills/list` method of the [Skills extension](https://learn.microsoft.com/agent-framework/agents/skills).

For an agent that reads skills from disk, copy the [`baseport` folder](https://github.com/melosso/baseport/tree/main/Source/Baseport/Skills/baseport) to its skill directory, for example `~/.claude/skills/baseport`.
