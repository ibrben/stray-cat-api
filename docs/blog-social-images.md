# Stored blog social images

Public blog list, ID detail and slug detail return nullable `socialImageUrl`. It is server-owned and absent from create/update DTOs. Original featured images remain unchanged. Frontend selects socialImageUrl, then cover, then default artwork.

All tracked async blog saves run publication generation before the database save. This includes direct published creation, draft publication, guest approval through normal update, and published edits. Pending-review/draft saves do not render and clear stored image metadata. Published title, effective publisher (PublisherName then Author), cover URL, UTC displayed date, renderer or bundled font changes produce a SHA256 versioned `blog-social/<hash>.png` key. Unrelated content edits reuse the image. Cover objects must use immutable/versioned URLs; replacing bytes at an unchanged cover URL is not detected.

A render or R2 failure prevents the publication/edit save and returns 503 `social_image_generation_failed` on normal blog publication endpoints. The existing persisted post remains unchanged. Retry the same edit after fixing the renderer, cover or storage. Upload happens first; if the subsequent DB save fails it can leave an unreferenced immutable object, which can be removed by a later storage retention process. No crawler-time rendering exists. SocialImageHash is an optimistic concurrency token; a conflicting artwork update must reload and retry rather than overwrite another artwork version. Synchronous blog writes are refused; use SaveChangesAsync.

## Runtime

The renderer is Python/Pillow with RAQM (HarfBuzz/FriBidi), never Pillow's basic layout engine. It fails explicitly if RAQM is unavailable. Dockerfile installs python3, python3-pil and libraqm0. Host deployments must install equivalent packages and configure `SocialImages:PythonExecutable` if python3 is not the desired executable. Check `python3 -c "from PIL import features; assert features.check('raqm')"`. The macOS Python 3.9 Pillow wheel tested here lacks RAQM; Linux verification used an isolated container. No Python shell interpolation is used.

Bundled `SocialImages/assets/NotoSansThai.ttf` is Noto Sans Thai, licensed under SIL Open Font License 1.1; the bundled OFL.txt includes attribution and full license. Assets and renderer are copied into build and publish outputs. Fonts are never fetched at runtime. Images are 1200x630 RGB PNG, centered cover crop, bottom gradient, white wrapped title, publisher initial/name and date, with 64px side margins. Missing covers use HOMESTRAY branding. Wrapping preserves combining marks; Thai wraps at mark-safe clusters rather than dictionary word boundaries.

R2 uses existing `CloudflareR2:ServiceUrl`, AccessKeyId, SecretAccessKey and BucketName. `CloudflareR2:CdnUrl` (or BaseUrl) must be an absolute public HTTPS CDN base without credentials/query. The bucket/custom domain must make uploaded objects publicly readable; the uploader does not change bucket ACLs. PNGs use immutable one-year cache headers, not expiring signed URLs.

Approved cover hosts are the CDN hostname plus exact `SocialImages:AllowedCoverHosts` entries. Only HTTPS port443 without userinfo/query/fragment is accepted. Redirects and proxies are disabled; DNS is validated and pinned, private/local address ranges rejected, fetch timeout10s, byte limit8MiB, overall render/upload deadline30s, decoded image limit24M pixels. Only actual PNG/JPEG/WebP images are decoded. Signed cover URLs are deliberately rejected. Never log storage credentials or image payloads.

## Migration/backfill

Apply migrations before deploying code:

```sh
dotnet ef database update --context StrayCatDbContext --project StrayCat.Infrastructure --startup-project StrayCat.API
```

AddBlogSocialImages adds only nullable SocialImageUrl and SocialImageHash on blogs. The old snapshot omitted already-migrated invitation fields; its catch-up is metadata only. Review existing migration history before applying to a database.

With normal deployment connection/storage settings, run the explicit backfill process:

```sh
dotnet StrayCat.API.dll --backfill-blog-social-images
```

It checks published posts in ID-ordered batches of50, renders/uploads as necessary and saves each successful result. It exits on failure with nonzero process status; fix the cause and rerun. Matching hashes skip work, so restarting resumes safely. It does not start an HTTP server or seed sample data. For forced regeneration after mutable cover replacement, clear that post's SocialImageHash in a controlled maintenance operation and rerun. Normal artwork edits automatically regenerate.

## Validation

`StrayCat.SocialImages.Tests` runs against an isolated PostgreSQL container and a real RAQM renderer with fake storage. Run `python3 tests/run_blog_social_images.py` (or --no-restore after restore) with OG_TEST_PYTHON pointing to a RAQM-enabled Python executable. The runner provisions and removes its own database; it never uses application credentials. The test exercises pending/draft, publish/approval, English/Thai rendering, unrelated edits, title/publisher/date regeneration, DTO mapping, failed upload atomicity and unsafe cover rejection. The generated Thai preview is `/tmp/straycat-og-thai.png` during local tests. Live R2 upload/public CDN delivery requires deployment smoke verification; no production storage or database is changed by tests.

## Upload confirmation order

`POST /api/blogimages/presigned-url` returns the existing `{fileName,presignedUrl,imageUrl,expiresIn}` shape with a new GUID filename on every call. Even when `isFeaturedImage:true`, this operation does not update the blog. After a successful browser PUT, call `POST /api/blogimages/confirm-upload` with `{blogId,fileName,displayOrder,isFeaturedImage:true}` using the returned filename. Confirmation verifies a nonempty object with an authenticated R2 HEAD request, then saves the gallery record, featured URL and generated OG image together. Missing object returns409 `upload_not_found`; render/upload failure returns503 `social_image_generation_failed`. Reload/retry on409 `blog_changed`. Transient storage/save failures return503 `upload_confirmation_failed`. Failed confirmation preserves the persisted cover/OG and detaches the unsaved gallery insert. Repeating a successful confirmation does not add another gallery record or regenerate unchanged artwork.

Confirmation filenames must match this blog's newly generated versioned name. Older clients using the blogimages endpoint must send the new `isFeaturedImage` confirmation flag; it defaults false for gallery uploads. Existing editor `/api/blogs/presigned-url` remains a separate compatible temporary-upload flow: fileName-only requests (including no blogId) remain supported, responses retain their fields and tmp folder, and URLs are now unique. The editor must continue awaiting PUT before saving featuredImageUrl through the blog update endpoint; it does not need the new confirmation endpoint.

Upload-order regression command: `python3 tests/run_blog_social_images.py --no-restore --filter FullyQualifiedName~UploadOrderTests`. It uses isolated PostgreSQL with fake object HEAD and OG generation; no R2 credentials or live uploads are used.
