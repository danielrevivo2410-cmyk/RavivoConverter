# Ravivo Converter — Complete Starter

A responsive Hebrew RTL audio workspace built with ASP.NET Core 8.

## Included
- Gradient UI with three sections: combined search, YouTube playlist metadata, and local file conversion.
- YouTube Data API search and public playlist metadata display.
- iTunes Search API results with short preview playback where supplied.
- Jamendo catalog search and download links only when the API marks downloading as allowed.
- Local audio/video upload and MP3 conversion through FFmpeg.
- One converted file downloads as MP3; multiple files download as ZIP.
- Upload validation: maximum 20 files, 100 MB per file, extension allow-list, unique temporary job directory, process timeout, and cleanup.

## Requirements
- .NET 8 SDK
- FFmpeg installed on the machine running the server
- YouTube Data API v3 key (for YouTube search and playlists)
- Jamendo API Client ID (for Jamendo catalog search)

## Run locally
Open a terminal in this folder:

```bash
dotnet restore
dotnet user-secrets init
dotnet user-secrets set "YouTube:ApiKey" "YOUR_YOUTUBE_API_KEY"
dotnet user-secrets set "Jamendo:ClientId" "YOUR_JAMENDO_CLIENT_ID"
dotnet run
```

Open the local URL printed by ASP.NET Core.

Do not commit API keys to GitHub. For production, set environment variables:
- `YouTube__ApiKey`
- `Jamendo__ClientId`
- `FFmpeg__Path`

If FFmpeg is not on PATH, set `FFmpeg:Path` to its full executable path.

## Important usage and rights
- YouTube results and playlist entries are metadata links only. This project does not download or extract media from YouTube.
- iTunes preview clips are supplied for preview use; follow Apple's applicable terms.
- Jamendo download buttons appear only when its API reports downloads are allowed. Review the license for each track and the provider's terms before reuse.
- The local converter is intended only for files you own or are authorized to process. You are responsible for ensuring you have the necessary rights.
- Do not expose this development server publicly without adding authentication, rate limiting, malware scanning, storage quotas, HTTPS, and operational monitoring.

## Deployment checklist
Before public deployment:
1. Add authentication or per-user quotas.
2. Add rate limiting and request size limits at the reverse proxy.
3. Run behind HTTPS.
4. Use a non-root service account and a patched FFmpeg build.
5. Consider malware scanning and content validation for untrusted uploads.
6. Store secrets in the hosting provider's secret manager.
7. Add logs/monitoring without logging uploaded content or secrets.
8. Review YouTube, Apple, and Jamendo API terms and quotas.

## Current limitations
- Playlist metadata endpoint displays the first page (up to 50 entries); pagination can be added.
- YouTube search currently searches videos except when the playlist filter is selected.
- The project is a local/development starter, not a production-hosted service.
- No accounts, saved favorites, or persistent user library yet.
