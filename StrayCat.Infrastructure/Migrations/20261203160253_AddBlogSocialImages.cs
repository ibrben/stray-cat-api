using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace StrayCat.Infrastructure.Migrations;
public partial class AddBlogSocialImages : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.AddColumn<string>(name: "SocialImageUrl", table: "blogs", type: "character varying(2048)", maxLength: 2048, nullable: true);
        m.AddColumn<string>(name: "SocialImageHash", table: "blogs", type: "character varying(64)", maxLength: 64, nullable: true);
    }
    protected override void Down(MigrationBuilder m)
    {
        m.DropColumn(name: "SocialImageUrl", table: "blogs");
        m.DropColumn(name: "SocialImageHash", table: "blogs");
    }
}
