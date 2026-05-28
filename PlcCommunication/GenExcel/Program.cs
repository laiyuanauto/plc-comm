using System;
using System.IO;
using OfficeOpenXml;

ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

var outputPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "WinCC_Variables.xlsx");

using var package = new ExcelPackage();
var ws = package.Workbook.Worksheets.Add("变量");

ws.Cells[1, 1].Value = "变量名";
ws.Cells[1, 2].Value = "数据类型";
ws.Cells[1, 3].Value = "备注";

for (int i = 1; i <= 9000; i++)
{
    string name = i < 10 ? $"Data0{i}" : $"Data{i}";
    string dataType = i <= 14 ? "Real" : "DInt";

    ws.Cells[i + 1, 1].Value = name;
    ws.Cells[i + 1, 2].Value = dataType;
    ws.Cells[i + 1, 3].Value = "";
}

package.SaveAs(new FileInfo(outputPath));
Console.WriteLine($"已生成: {outputPath}");
