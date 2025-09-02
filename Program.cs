using System.Collections.Concurrent;
using System.Text;
using System.Security.Claims;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.OpenApi.Models;
using System.Net.Mail;
using System.Text.Json;
using UserManagementAPI.Models;

var users = new ConcurrentDictionary<int, User>();

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(opt =>
{
    opt.SwaggerDoc("v1", new OpenApiInfo { Title = "UserManagementAPI", Version = "v1" });
    opt.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        In = ParameterLocation.Header,
        Description = "Please enter JWT token in the format: Bearer <token>",
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT"
    });
    opt.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            new string[] { }
        }
    });
});

var app = builder.Build();

// Error-handling middleware (first)
app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (Exception ex)
    {
        context.Response.StatusCode = 500;
        context.Response.ContentType = "application/json";
        var errorJson = System.Text.Json.JsonSerializer.Serialize(new { error = $"Internal server error: { ex.Message}" });
        await context.Response.WriteAsync(errorJson);
    }
});

// Authentication middleware (next)
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/users"))
    {
        var token = context.Request.Headers["Authorization"].FirstOrDefault();
        var config = app.Services.GetRequiredService<IConfiguration>();
        if (!IsValidToken(token ?? string.Empty, config))
        {
            context.Response.StatusCode = 401;
            context.Response.ContentType = "application/json";
            var errorJson = System.Text.Json.JsonSerializer.Serialize(new { error = "Unauthorized: Invalid or missing token." });
            await context.Response.WriteAsync(errorJson);
            return;
        }
    }
    await next();
});

/// <summary>
/// Login and get JWT token
/// </summary>
app.MapPost("/login", (LoginRequest login, IConfiguration config) =>
{
    var user = users.Values.FirstOrDefault(u => u.Name == login.Username && u.Email == login.Email);
    if (user == null)
        return Results.Unauthorized();

    var claims = new[]
    {
        new Claim("sub", user.Name),
        new Claim("email", user.Email),
        new Claim("jti", Guid.NewGuid().ToString())
    };
    var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(config["Jwt:Key"]));
    var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
    var expires = DateTime.UtcNow.AddMinutes(int.Parse(config["Jwt:ExpireMinutes"] ?? "60"));
    var token = new JwtSecurityToken(
        issuer: config["Jwt:Issuer"],
        audience: config["Jwt:Audience"],
        claims: claims,
        expires: expires,
        signingCredentials: creds
    );
    var jwt = new JwtSecurityTokenHandler().WriteToken(token);
    return Results.Ok(new { token = jwt });
})
    .WithName("Login")
    .WithTags("Auth");

/// <summary>
/// Display all users
/// </summary>
app.MapGet("/users", () => {
    Console.WriteLine($"GET /users: Returned {users.Count} users");
    return users.Values.ToList();
})
    .WithName("GetUsers")
    .WithTags("Users");

// Logging middleware (last)
app.Use(async (context, next) =>
{
    var method = context.Request.Method;
    var path = context.Request.Path;
    await next();
    var statusCode = context.Response.StatusCode;
    Console.WriteLine($"[{DateTime.Now}] {method} {path} => {statusCode}");
});

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

users.TryAdd(1, new User { Id = 1, Name = "Default", Email = "default@email.com" });

/// <summary>
/// Get a user by ID
/// </summary>
app.MapGet("/users/{id}", (int id) =>
{
    if (users.TryGetValue(id, out var user))
    {
        Console.WriteLine($"GET /users/{{id}}: Found user with id {id}");
        return Results.Ok(user);
    }
    Console.WriteLine($"GET /users/{{id}}: User id {id} not found");
    return Results.Json(new { error = "User not found." }, statusCode: 404);
})
    .WithName("GetUserById")
    .WithTags("Users");

/// <summary>
/// Add a new user
/// </summary>
app.MapPost("/users", (User user) =>
{
    if (string.IsNullOrWhiteSpace(user.Name))
    {
        Console.WriteLine("POST /users: User name is required");
        return Results.Json(new { error = "User name is required." }, statusCode: 400);
    }
    if (user.Name.Length > 50)
    {
        Console.WriteLine("POST /users: User name too long");
        return Results.Json(new { error = "User name too long." }, statusCode: 400);
    }
    if (users.Values.Any(u => u.Name == user.Name))
    {
        Console.WriteLine($"POST /users: User name '{user.Name}' already exists");
        return Results.Json(new { error = "User name already exists." }, statusCode: 400);
    }
    if (string.IsNullOrWhiteSpace(user.Email))
    {
        Console.WriteLine("POST /users: Email is required");
        return Results.Json(new { error = "Email is required." }, statusCode: 400);
    }
    if (!IsValidEmail(user.Email))
    {
        Console.WriteLine($"POST /users: Invalid email address '{user.Email}'");
        return Results.Json(new { error = "Invalid email address." }, statusCode: 400);
    }
    int nextId = users.IsEmpty ? 1 : users.Keys.Max() + 1;
    user.Id = nextId;
    users.TryAdd(user.Id, user);
    Console.WriteLine($"POST /users: Created user with id {user.Id}");
    return Results.Created($"/users/{user.Id}", user);
})
    .WithName("CreateUser")
    .WithTags("Users");

/// <summary>
/// Update an existing user
/// </summary>
app.MapPut("/users/{id}", (int id, User updatedUser) =>
{
    if (!users.TryGetValue(id, out var user))
    {
        Console.WriteLine($"PUT /users/{{id}}: User id {id} not found");
        return Results.Json(new { error = "User not found." }, statusCode: 404);
    }
    if (string.IsNullOrWhiteSpace(updatedUser.Name))
    {
        Console.WriteLine($"PUT /users/{{id}}: User name is required");
        return Results.Json(new { error = "User name is required." }, statusCode: 400);
    }
    if (updatedUser.Name.Length > 50)
    {
        Console.WriteLine($"PUT /users/{{id}}: User name too long");
        return Results.Json(new { error = "User name too long." }, statusCode: 400);
    }
    if (string.IsNullOrWhiteSpace(updatedUser.Email))
    {
        Console.WriteLine($"PUT /users/{{id}}: Email is required");
        return Results.Json(new { error = "Email is required." }, statusCode: 400);
    }
    if (!IsValidEmail(updatedUser.Email))
    {
        Console.WriteLine($"PUT /users/{{id}}: Invalid email address '{updatedUser.Email}'");
        return Results.Json(new { error = "Invalid email address." }, statusCode: 400);
    }
    user.Name = updatedUser.Name;
    user.Email = updatedUser.Email;
    users[id] = user;
    Console.WriteLine($"PUT /users/{{id}}: Updated user with id {id}");
    return Results.Ok(user);
})
    .WithName("UpdateUser")
    .WithTags("Users");

/// <summary>
/// Remove a user
/// </summary>
app.MapDelete("/users/{id}", (int id) =>
{
    if (!users.TryRemove(id, out var _))
    {
        Console.WriteLine($"DELETE /users/{{id}}: User id {id} not found");
        return Results.Json(new { error = "User not found." }, statusCode: 404);
    }
    Console.WriteLine($"DELETE /users/{{id}}: Deleted user with id {id}");
    return Results.Ok();
})
    .WithName("DeleteUser")
    .WithTags("Users");

// Email validation helper
static bool IsValidEmail(string email)
{
    try
    {
        var addr = new System.Net.Mail.MailAddress(email);
        return addr.Address == email;
    }
    catch
    {
        return false;
    }
}

// JWT token validation helper
static bool IsValidToken(string token, IConfiguration config)
{
    if (string.IsNullOrWhiteSpace(token) || !token.StartsWith("Bearer ")) return false;
    var jwt = token.Substring("Bearer ".Length);
    var jwtHandler = new JwtSecurityTokenHandler();
    var key = config["Jwt:Key"];
    var issuer = config["Jwt:Issuer"];
    var audience = config["Jwt:Audience"];
    try
    {
        jwtHandler.ValidateToken(jwt, new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = issuer,
            ValidAudience = audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key))
        }, out _);
        return true;
    }
    catch
    {
        return false;
    }
}

app.Run();