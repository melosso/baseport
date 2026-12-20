---
title: Files and uploads
description: "File fields, the storage API and upload serving"
---

# Files and uploads

A `file` field renders a file input in forms and the console. In the console and the records API, files are saved to `uploads/public/` next to the database and the field stores the file's URL. Forms store files privately, see [Form files](#form-files).

## Buckets

Buckets are declared in **Settings > Host > Buckets**. An undeclared or disabled bucket returns `404`.

| Setting                | Effect                                                                                          |
| ---------------------- | ----------------------------------------------------------------------------------------------- |
| Visibility             | Public or private. Chosen when the bucket is created; it cannot change afterwards               |
| Name                   | URL segment: 1 to 32 characters of lower-case letters, digits and hyphens                       |
| Enabled                | Off returns `404`                                                                               |
| Methods                | `GET`, `POST`, `DELETE`, combined with the API token's methods; `405` otherwise                 |
| Accept end-user tokens | Off returns `403` for end-user JWTs                                                             |
| File size limit        | 1 to 25 MB per file, `413` above it                                                             |
| Accepted types         | Comma separated MIME types, e.g. `image/*, application/pdf`; empty accepts all. `415` otherwise |

The type is derived from the file extension.

A public bucket has the storage API below and serves every file at its `/uploads/` URL. A private bucket has neither: only forms write to it, and each download is authorized. `/api/v1/files/{bucket}` answers `404` for a private bucket.

## Form files

A file sent with a form is an attachment of its record. Select the field in the form editor and set **Store files in**:

| Destination    | Where the bytes are                                                     |
| -------------- | ----------------------------------------------------------------------- |
| Database       | In `baseport.db`, the default                                           |
| Private bucket | In `uploads/private/{bucketId}/`, under a random name without extension |

Both destinations have the same downloads and permissions. One form can use both. The choice is part of the published release and applies to new uploads; stored files stay where they are.

Accepted by default: `.png`, `.jpg`, `.jpeg`, `.gif`, `.webp`, `.pdf`, `.txt`, `.csv` and `.json`. The content has to match the extension. A bucket narrows this list with **Accepted types**. It accepts `.svg` and `.zip` only when `image/svg+xml` or `application/zip` is named there.

A private bucket that a form or a stored file uses cannot be deleted. Renaming it changes nothing on disk.

The `private-files` job deletes private files that no attachment refers to: replaced files, files of deleted records and interrupted uploads. It skips files younger than one hour.

### Malware scanning

Set `Baseport:FileScanner` to a [ClamAV](https://docs.clamav.net/) `clamd` address, either `host:port` or the path of its Unix socket. Every form file is streamed to it before it is stored. An infected file is refused with `422`. If the scanner is unreachable, times out after 30 seconds or gives no verdict, the upload is refused with `503`. Set `StreamMaxLength` in `clamd.conf` to at least 25 MB.

Console, records API and bucket uploads are not scanned.

## Uploading

```bash
curl -X POST http://localhost:5000/api/v1/files/invoices \
  -H "Authorization: Bearer $TOKEN" \
  -F file=@invoice.pdf
```

```json
{
  "id": "invoices/Kf3nQ8xR2vLmA9dTbW.pdf",
  "bucket": "invoices",
  "name": "Kf3nQ8xR2vLmA9dTbW.pdf",
  "url": "http://localhost:5000/uploads/invoices/Kf3nQ8xR2vLmA9dTbW.pdf",
  "size": 184320,
  "content_type": "application/pdf"
}
```

The returned `url` is the value for a `file` field.

| Route                                  | Action                                   |
| -------------------------------------- | ---------------------------------------- |
| `POST /api/v1/files/{bucket}`          | Upload one file as `multipart/form-data` |
| `GET /api/v1/files/{bucket}/{name}`    | Read it back, with range requests        |
| `DELETE /api/v1/files/{bucket}/{name}` | Delete it                                |

All three require a bearer token. Files are stored under `uploads/public/{bucket}/`. Deleting a bucket keeps its files and their URLs.

## Limits

| Limit                         | Value                                                                                     |
| ----------------------------- | ----------------------------------------------------------------------------------------- |
| File size                     | 25 MB, or lower per bucket                                                                |
| Extensions                    | `.png`, `.jpg`, `.jpeg`, `.gif`, `.webp`, `.svg`, `.pdf`, `.txt`, `.csv`, `.json`, `.zip` |
| Instance total                | **Upload storage (MB)** in **Settings > Host**, default 10,240 MB                         |
| Free disk                     | Uploads are refused below 1 GB free, `507`                                                |
| `POST /api/v1/files/{bucket}` | 30 per minute per client                                                                  |

Stored names are 22 random characters plus the original extension; the uploaded filename is not used. The instance total is approximate under concurrent uploads; the free-disk floor is the hard limit.

## Serving

`uploads/public/` is served at `/uploads` as static files without authentication, so a stored URL works in any client.

:::warning
A public upload is protected only by its unguessable name (22 characters, 132 bits). Anyone with the URL can share it. Use a form with private storage for confidential files. A reverse proxy that serves `/uploads` from disk must point at `uploads/public/`, never at `uploads/`.
:::

## Unused files

The `file-deletions` job removes files in the `uploads/public/` root that no record refers to. Bucket folders are not swept. The job is off by default: a file not yet attached to a record is indistinguishable from an abandoned one.

References are matched on the `/uploads/` path segment in each record's JSON; a filename in a text field is not a reference. The job is scheduled under **Settings** with the other [jobs](/docs/going-to-production).
