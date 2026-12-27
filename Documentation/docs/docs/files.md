---
title: Files and uploads
description: "File fields, the storage API and upload serving"
---

# Files and uploads

A `file` field stores an uploaded file. The storage depends on the source of the upload:

| Source                   | Storage                                       | Access                                     |
| ------------------------ | --------------------------------------------- | ------------------------------------------ |
| Console, records API     | `uploads/public/`. The field contains the URL | Anyone with the URL                        |
| [Storage API](#uploading) | `uploads/public/{bucket}/`                    | Anyone with the URL                        |
| [Forms](#form-files)     | The database or a private bucket              | Each download is authorized                |

## Buckets

Buckets are declared in **Settings > Buckets**. An undeclared or disabled bucket returns `404`.

| Setting                | Effect                                                                                          |
| ---------------------- | ----------------------------------------------------------------------------------------------- |
| Visibility             | Public or private. Fixed when the bucket is created                                             |
| Name                   | URL segment: 1 to 32 characters of lower-case letters, digits and hyphens                       |
| Enabled                | Off returns `404`                                                                               |
| Methods                | `GET`, `POST`, `DELETE`, combined with the methods of the API token. `405` otherwise            |
| Accept end-user tokens | Off returns `403` for end-user JWTs                                                             |
| File size limit        | 1 to 25 MB per file, `413` above it                                                             |
| Accepted types         | Comma separated MIME types, such as `image/*, application/pdf`. Empty accepts all. `415` otherwise |

The type is derived from the file extension. The storage API returns `404` for a private bucket: only forms write to it. Deleting a public bucket retains its files and their URLs.

## Form files

A file sent with a form is an attachment of its record. Select the field in the form editor and set **Store files in**:

| Destination    | Location                                                                |
| -------------- | ----------------------------------------------------------------------- |
| Database       | In `baseport.db`, the default                                           |
| Private bucket | In `uploads/private/{bucketId}/`, under a random name without extension |

Both destinations have the same permissions. One form can use both. The setting is part of the published release and applies to new uploads. Stored files are not moved.

Accepted by default: `.png`, `.jpg`, `.jpeg`, `.gif`, `.webp`, `.pdf`, `.txt`, `.csv` and `.json`. The content must match the extension. **Accepted types** on the bucket restricts this list. `.svg` and `.zip` require `image/svg+xml` or `application/zip` in **Accepted types**.

A private bucket that a form or a stored file uses cannot be deleted. Renaming a bucket does not change the files on disk.

### Malware scanning

Set `Baseport:FileScanner` to a [ClamAV](https://docs.clamav.net/) `clamd` address, either `host:port` or the path of its Unix socket. Every form file is scanned before it is stored. Set `StreamMaxLength` in `clamd.conf` to at least 25 MB.

| Status | Cause                                                              |
| ------ | ------------------------------------------------------------------ |
| `422`  | The file is infected                                               |
| `503`  | The scanner is unreachable, returns no verdict, or exceeds 30 seconds |

Console, records API and storage API uploads are not scanned.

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
| `GET /api/v1/files/{bucket}/{name}`    | Read the file, with range requests       |
| `DELETE /api/v1/files/{bucket}/{name}` | Delete the file                          |

All three require a bearer token.

## Limits

| Limit                         | Value                                                                                     |
| ----------------------------- | ----------------------------------------------------------------------------------------- |
| File size                     | 25 MB, or lower per bucket                                                                |
| Extensions                    | `.png`, `.jpg`, `.jpeg`, `.gif`, `.webp`, `.svg`, `.pdf`, `.txt`, `.csv`, `.json`, `.zip` |
| Instance total                | **Upload storage (MB)** in **Settings > Host**, default 10,240 MB                         |
| Free disk                     | Uploads are refused below 1 GB free, `507`                                                |
| `POST /api/v1/files/{bucket}` | 30 per minute per client                                                                  |

Stored names have 22 random characters and the original extension. The uploaded filename is not used. Concurrent uploads can exceed the instance total. The free disk limit is exact.

## Serving

`uploads/public/` is served at `/uploads` as static files without authentication.

::: warning
The random name (132 bits) is the only protection of a public upload. Use a form for confidential files. A reverse proxy that serves `/uploads` from disk must use `uploads/public/`, never `uploads/`.
:::

## Unused files

Two [jobs](/docs/going-to-production#jobs) delete unused files. Both skip files younger than one hour.

| Job              | Default | Deletes                                                                                         |
| ---------------- | ------- | ----------------------------------------------------------------------------------------------- |
| `private-files`  | on      | Private files without an attachment: replaced files, files of deleted records, interrupted uploads |
| `file-deletions` | off     | Files in the `uploads/public/` root without a reference in a record, and unfinished uploads      |

`file-deletions` cannot distinguish an abandoned file from a file that is not attached to a record yet. It does not delete files in bucket folders. A reference is an `/uploads/` path in the JSON of a record. A filename in a text field is not a reference.
