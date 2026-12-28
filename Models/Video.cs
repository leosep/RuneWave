using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace SpotifyClone.Models;

[Index(nameof(UserId))]
public class Video
{
    public int Id { get; set; }

    [Required]
    public string Title { get; set; } = "";

    [Required]
    public string FilePath { get; set; } = "";

    [Required]
    [MaxLength(450)]
    public string UserId { get; set; } = ""; // Foreign key to IdentityUser

    /// <summary>Null when the file does not say how long it is.</summary>
    public int? DurationSeconds { get; set; }

    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}
