using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace YoursTruly.Data.Migrations
{
    /// <summary>Gives the people in the very first lists a source.
    ///
    /// PersonSource added the column with an empty default, so anybody already in a list
    /// made before it came out with a Source of "" — which is no name of the enum, reads
    /// back as 0, and is written back as "0". Every person in a list that old came from
    /// a file: typing somebody in by hand arrived later, along with the column.
    ///
    /// Data only; the model is unchanged, so this was scaffolded empty and filled in by
    /// hand. MigrationUpgradeTests builds such a list and opens it.</summary>
    public partial class SourceForTheFirstLists : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "UPDATE People SET Source = 'Imported' WHERE Source IS NULL OR Source = '' OR Source = '0';");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo: "" was never a value anybody chose.
        }
    }
}
