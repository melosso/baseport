---
title: MCP and agent skill
description: "Give AI agents access to published tables and buckets through the Model Context Protocol"
---

# MCP and agent skill

Baseport includes a [Model Context Protocol](https://modelcontextprotocol.io) (MCP) server. An AI agent can use it to read and change published tables and buckets. The server is off by default.

## Enabling

Set `Baseport:McpEnabled` to `true` in `appsettings.json`, or `BASEPORT_MCP_ENABLED=true` in `.env`, and restart. The endpoint is `/api/mcp`. It uses the Streamable HTTP transport and keeps no sessions.

## Connecting

The client sends an account's API token or a user JWT as a bearer token. For Claude Code:

```bash
claude mcp add --transport http baseport https://baseport.example.com/api/mcp --header "Authorization: Bearer $TOKEN"
```

Create a separate account for each agent. Give its token only the methods the agent needs: a token with `GET` alone cannot change data. [Access rules](/docs/access-rules) limit the rows.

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
| `upload_file`     | `POST`                | Store a file of up to 3 MB                                   |
| `get_file`        | `GET`                 | Read a file of up to 1 MB                                    |
| `delete_file`     | `DELETE`              | Delete a file                                                |

Each record and file tool calls the matching [REST route](/docs/api). Method switches, access rules, field rules, customer scope and validation are the same. Errors contain the same problem document.

- `run_transaction` checks the method of each operation, as the REST route does.
- [Proxy tables](/docs/proxy-tables) are not listed.
- If **OpenAPI document** is off in Settings, `list_tables`, `describe_table` and `list_buckets` refuse user JWTs. API tokens still work.
- Tables, forms, accounts, settings and SQL have no tools. They require a console session.

Writes appear in the audit log with their method, path and status. Reads are not logged.

## Limits

| Limit              | Value                      |
| ------------------ | -------------------------- |
| Requests           | 120 per minute per client  |
| Request body       | 4 MB                       |
| Time per request   | 30 s                       |

## Untrusted text

Visitors can write text into records through forms, and an agent reads that text. A record can contain instructions meant for the agent. The server tells agents to ignore them, but a model can still follow them. Limit the damage with a token that has only the methods and rows the agent needs, and let your client ask for approval before a write.

## Agent skill

The skill teaches an agent how to use the tools and the REST API: paging, bulk changes, version checks and errors. The server publishes it as the resource `skill://baseport/SKILL.md` and in the experimental `skills/list` method of the [Skills extension](https://learn.microsoft.com/agent-framework/agents/skills).

For an agent that reads skills from disk, copy the [`baseport` folder](https://github.com/melosso/baseport/tree/main/Source/Baseport/Skills/baseport) to its skill directory, for example `~/.claude/skills/baseport`.
