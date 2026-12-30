# RuneWave

RuneWave is a music and video streaming web application built with ASP.NET Core, inspired by Spotify. It allows users to upload, organize, and stream their music collection with features like playlists, favorites, and recently played tracks.

## Features

- **User Authentication**: Secure login and registration system
- **Music Upload**: Scan and import MP3 files from a specified folder
- **Music Playback**: Stream audio files with a responsive player
- **Video Streaming**: Import videos from a folder (MP4, M4V, MOV, WebM, OGV, MKV) and watch them, jumping to any point
- **Movies**: Subtitles, posters, audio tracks, resume where you left off, and conversion of formats browsers can't play
- **Playlists**: Create and manage custom playlists
- **Favorites**: Mark songs as favorites for quick access
- **Recently Played**: View recently played songs
- **Continuous Playback**: Music keeps playing while you browse, and resumes after a reload
- **Queue**: Play next, add to queue, shuffle and repeat
- **Search**: Find songs, playlists and radio stations as you type
- **Live Radio**: Listen to online stations
- **Keyboard Shortcuts**: Space, Ctrl+arrows, Ctrl+K and more (see the account menu)
- **Responsive Design**: Works on desktop and mobile devices
- **Album Art**: Automatic fetching of album artwork from iTunes API

## Technologies Used

- **Backend**: ASP.NET Core 9.0
- **Database**: SQL Server with Entity Framework Core
- **Frontend**: Razor views, plain CSS and JavaScript (no build step)
- **Audio Processing**: TagLib# for metadata extraction
- **Authentication**: ASP.NET Core Identity

## Prerequisites

- .NET 9.0 SDK
- SQL Server (or SQL Server Express)
- A folder containing MP3 files for music scanning

## Installation

1. Clone the repository:
   ```bash
   git clone https://github.com/leosep/RuneWave.git
   cd RuneWave
   ```

2. Update the connection string in `appsettings.json`:
   ```json
   "ConnectionStrings": {
     "DefaultConnection": "Server=your-server;Database=RuneWaveDB;User Id=your-user;Password=your-password;TrustServerCertificate=True"
   }
   ```

3. Set the music folder path in `appsettings.json`:
   ```json
   "MusicFolder": "C:\\Path\\To\\Your\\Music\\Folder"
   ```

4. Set the video folder path in `appsettings.json`:
   ```json
   "VideoFolder": "C:\\Path\\To\\Your\\Video\\Folder"
   ```
   MP4 with H.264 video and AAC audio plays in every browser without conversion.

   Optional: install [FFmpeg](https://ffmpeg.org/download.html) (`ffmpeg` and `ffprobe`) to get thumbnails, the subtitles and audio tracks inside MKV files, and conversion of AC3, DTS, HEVC, AVI and others:
   - `FfmpegFolder`: folder that contains the two programs. Empty means they are in the PATH.
   - `VideoCacheFolder`: where converted copies are kept. The site needs permission to write in it. Empty means the temporary folder.
   - `VideoCacheMaxGB`: when the copies pass this size, those watched longest ago are deleted.

5. Create or update the database. Run this again after installing a new version:
   ```bash
   dotnet tool install --global dotnet-ef
   dotnet ef database update
   ```

6. Run the application:
   ```bash
   dotnet run
   ```

7. Navigate to `https://localhost:7227` in your browser.

### Security settings

- Set `"AllowRegistration": false` in `appsettings.json` once everyone has an account, if the site can be reached from the internet. Otherwise anyone can sign up.
- Use a SQL Server login that only has access to this database, not `sa`.
- Do not commit real passwords. Use the `ConnectionStrings__DefaultConnection` environment variable instead.

## Usage

1. **Register/Login**: Create an account or log in with existing credentials.

2. **Scan Music**: Click "Scan Music Folder" to import MP3 files from the specified folder.

3. **Browse Songs**: View, filter and sort your music library.

4. **Play Music**: Double-click a song (or tap it on a phone) to start streaming. Right-click it for more options.

5. **Create Playlists**: Click + in Your Library. Drag songs to reorder them.

6. **Add Favorites**: Click the heart to add songs to your favorites.

7. **View Recently Played**: Access the Recently Played section to see your listening history.

8. **Watch Videos**: Open Videos and click "Scan video folder", then choose a video. Videos share the player with music and radio: the same bar, queue and volume. If you leave the page, the video goes on in a miniature; click it to return.

   Files next to a movie are used when they share its name. For `Movie.mp4`:
   - Subtitles: `Movie.srt`, `Movie.es.srt`, `Movie.en.vtt`
   - Poster: `Movie.jpg` or `Movie-poster.jpg`; or `poster.jpg` if the movie has a folder of its own

## Project Structure

- `Controllers/`: ASP.NET Core controllers
- `Models/`: Entity Framework models
- `Views/`: Razor views
- `Services/`: Business logic services
- `Data/`: Database context and migrations
- `wwwroot/`: Static files (CSS, JS, images)

## Contributing

1. Fork the repository
2. Create a feature branch
3. Make your changes
4. Submit a pull request

## License

This project is licensed under the MIT License.
