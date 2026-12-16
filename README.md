# RuneWave

RuneWave is a music streaming web application built with ASP.NET Core, inspired by Spotify. It allows users to upload, organize, and stream their music collection with features like playlists, favorites, and recently played tracks.

## Features

- **User Authentication**: Secure login and registration system
- **Music Upload**: Scan and import MP3 files from a specified folder
- **Music Playback**: Stream audio files with a responsive player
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

4. Run the application:
   ```bash
   dotnet run
   ```

5. Navigate to `https://localhost:7227` in your browser.

## Usage

1. **Register/Login**: Create an account or log in with existing credentials.

2. **Scan Music**: Click "Scan Music Folder" to import MP3 files from the specified folder.

3. **Browse Songs**: View, filter and sort your music library.

4. **Play Music**: Double-click a song (or tap it on a phone) to start streaming. Right-click it for more options.

5. **Create Playlists**: Click + in Your Library. Drag songs to reorder them.

6. **Add Favorites**: Click the heart to add songs to your favorites.

7. **View Recently Played**: Access the Recently Played section to see your listening history.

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
