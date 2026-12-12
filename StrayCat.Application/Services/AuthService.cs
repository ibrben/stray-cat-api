using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Cryptography.KeyDerivation;
using System.Security.Cryptography;
using StrayCat.Application.DTOs;
using StrayCat.Domain.Entities;
using StrayCat.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using StrayCat.Application.Common;
using StrayCat.Application.Interfaces;

namespace StrayCat.Application.Services
{
    public class AuthService : IAuthService
    {
        private readonly StrayCatDbContext _context;
        private readonly IConfiguration _configuration;
        private readonly IGoogleOAuthClient _googleOAuthClient;

        public AuthService(StrayCatDbContext context, IConfiguration configuration, IGoogleOAuthClient googleOAuthClient)
        {
            _context = context;
            _configuration = configuration;
            _googleOAuthClient = googleOAuthClient;
        }

        public async Task<LoginResponseDto?> LoginAsync(LoginRequestDto loginRequest)
        {
            // Find user by email
            var user = await _context.Organizers
                .FirstOrDefaultAsync(o => o.Email.ToLower() == loginRequest.Email.ToLower());

            if (user == null)
                return null;

            // Verify password
            if (!VerifyPassword(loginRequest.Password, user.PasswordHash))
                return null;

            // Check if user is active
            if (!user.IsActive)
                return null;

            // Generate JWT token
            var token = GenerateJwtToken(user);

            return new LoginResponseDto
            {
                Token = token,
                ExpiresAt = DateTime.UtcNow.AddHours(24),
                User = new UserDto
                {
                    Id = user.Id,
                    Email = user.Email,
                    Name = user.Name,
                    AvatarInitial = user.AvatarInitial,
                    ProfilePictureUrl = user.ProfilePictureUrl,
                    MobilePhone = user.MobilePhone,
                    IsVerified = user.IsVerified,
                    AcceptCash = user.AcceptCash,
                    IsActive = user.IsActive
                }
            };
        }

        public async Task<UserDto?> GetUserByIdAsync(int userId)
        {
            var user = await _context.Organizers.FindAsync(userId);
            if (user == null)
                return null;

            return new UserDto
            {
                Id = user.Id,
                Email = user.Email,
                Name = user.Name,
                AvatarInitial = user.AvatarInitial,
                ProfilePictureUrl = user.ProfilePictureUrl,
                MobilePhone = user.MobilePhone,
                IsVerified = user.IsVerified,
                AcceptCash = user.AcceptCash,
                IsActive = user.IsActive
            };
        }

        public async Task<bool> ValidateTokenAsync(string token)
        {
            try
            {
                var tokenHandler = new JwtSecurityTokenHandler();
                var key = Encoding.ASCII.GetBytes(_configuration["Jwt:Key"]!);
                
                tokenHandler.ValidateToken(token, new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(key),
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidIssuer = _configuration["Jwt:Issuer"],
                    ValidAudience = _configuration["Jwt:Audience"],
                    ClockSkew = TimeSpan.Zero
                }, out SecurityToken validatedToken);

                return validatedToken != null;
            }
            catch
            {
                return false;
            }
        }

        private bool VerifyPassword(string password, string hashedPassword)
        {
            // Extract salt from stored hash (assuming format: salt:hash)
            var parts = hashedPassword.Split(':');
            if (parts.Length != 2)
                return false;

            var salt = Convert.FromBase64String(parts[0]);
            var storedHash = parts[1];

            // Hash the provided password with the same salt
            var hashedInput = HashPassword(password, salt);
            
            return hashedInput == storedHash;
        }

        private string HashPassword(string password, byte[] salt)
        {
            var hashed = Convert.ToBase64String(KeyDerivation.Pbkdf2(
                password: password,
                salt: salt,
                prf: KeyDerivationPrf.HMACSHA256,
                iterationCount: 10000,
                numBytesRequested: 256 / 8));

            return $"{Convert.ToBase64String(salt)}:{hashed}";
        }

        private string GenerateJwtToken(Organizer user)
        {
            var tokenHandler = new JwtSecurityTokenHandler();
            var key = Encoding.ASCII.GetBytes(_configuration["Jwt:Key"]!);
            
            var tokenDescriptor = new SecurityTokenDescriptor
            {
                Subject = new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                    new Claim(ClaimTypes.Email, user.Email),
                    new Claim(ClaimTypes.Name, user.Name)
                }),
                Expires = DateTime.Now.AddHours(24),
                Issuer = _configuration["Jwt:Issuer"],
                Audience = _configuration["Jwt:Audience"],
                SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256Signature)
            };

            var token = tokenHandler.CreateToken(tokenDescriptor);
            return tokenHandler.WriteToken(token);
        }

        public async Task<GoogleSignInResult> ResolveGoogleUserAsync(string code, string codeVerifier, string nonceHash, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(codeVerifier) || string.IsNullOrWhiteSpace(nonceHash))
                return new(GoogleSignInStatus.Failed);

            // Exchange authorization code for tokens (PKCE-bound to this transaction)
            var tokenResponse = await _googleOAuthClient.ExchangeCodeAsync(code, codeVerifier, cancellationToken);
            if (tokenResponse == null || string.IsNullOrEmpty(tokenResponse.Id_token))
                return new(GoogleSignInStatus.Failed);

            // Validate ID token (signature, issuer, audience, expiry) and the transaction nonce
            var payload = await _googleOAuthClient.ValidateIdTokenAsync(tokenResponse.Id_token, cancellationToken);
            if (payload == null || string.IsNullOrEmpty(payload.Nonce) ||
                !OAuthCrypto.FixedTimeEquals(OAuthCrypto.Sha256Hex(payload.Nonce), nonceHash))
                return new(GoogleSignInStatus.Failed);

            if (string.IsNullOrWhiteSpace(payload.Email) || !payload.EmailVerified)
                return new(GoogleSignInStatus.Failed);

            // Find user by email
            var user = await _context.Organizers
                .FirstOrDefaultAsync(o => o.Email.ToLower() == payload.Email.ToLower(), cancellationToken);

            if (user == null)
            {
                user = new Organizer
                {
                    Email = payload.Email,
                    Name = payload.Name,
                    ProfilePictureUrl = payload.Picture,
                    IsActive = false
                };
                _context.Organizers.Add(user);
                await _context.SaveChangesAsync(cancellationToken);
                return new(GoogleSignInStatus.AccountInactive); // New users start inactive
            }

            if (!user.IsActive)
                return new(GoogleSignInStatus.AccountInactive);

            // Update user's Google info if not already set
            if (string.IsNullOrEmpty(user.GoogleId))
            {
                user.GoogleId = payload.Subject;
                user.ProfilePictureUrl ??= payload.Picture;
                user.UpdatedAt = DateTime.UtcNow;
                await _context.SaveChangesAsync(cancellationToken);
            }

            return new(GoogleSignInStatus.Success, user.Id);
        }

        public async Task<GoogleAuthResponseDto?> IssueGoogleSessionAsync(int userId)
        {
            var user = await _context.Organizers.FindAsync(userId);
            if (user == null || !user.IsActive)
                return null;

            return new GoogleAuthResponseDto
            {
                Token = GenerateJwtToken(user),
                ExpiresAt = DateTime.UtcNow.AddHours(24),
                User = new UserDto
                {
                    Id = user.Id,
                    Email = user.Email,
                    Name = user.Name,
                    AvatarInitial = user.AvatarInitial,
                    ProfilePictureUrl = user.ProfilePictureUrl,
                    MobilePhone = user.MobilePhone,
                    IsVerified = user.IsVerified,
                    AcceptCash = user.AcceptCash,
                    IsActive = user.IsActive
                }
            };
        }

        public async Task<UserDto?> GetUserByGoogleIdAsync(string googleId)
        {
            var user = await _context.Organizers
                .FirstOrDefaultAsync(o => o.GoogleId == googleId);
            
            if (user == null)
                return null;

            return new UserDto
            {
                Id = user.Id,
                Email = user.Email,
                Name = user.Name,
                AvatarInitial = user.AvatarInitial,
                ProfilePictureUrl = user.ProfilePictureUrl,
                MobilePhone = user.MobilePhone,
                IsVerified = user.IsVerified,
                AcceptCash = user.AcceptCash,
                IsActive = user.IsActive
            };
        }
    }
}
