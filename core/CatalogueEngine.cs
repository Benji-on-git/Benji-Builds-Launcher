using System;
using System.IO;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace BenjiBuilds.Launcher
{
    public class Product
    {
        public string id { get; set; }
        public string name { get; set; }
        public string category { get; set; }
        public string description { get; set; }
        public string status { get; set; }
        public string version { get; set; }
        public bool available { get; set; }
    }

    public class ProductCatalogue
    {
        public int catalogueVersion { get; set; }
        public List<Product> products { get; set; }
    }

    public static class CatalogueEngine
    {
        public static ProductCatalogue Load(string path)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException(
                    "Product catalogue not found.", path);

            JavaScriptSerializer serializer =
                new JavaScriptSerializer();

            ProductCatalogue catalogue =
                serializer.Deserialize<ProductCatalogue>(
                    File.ReadAllText(path));

            if (catalogue == null || catalogue.products == null)
                throw new InvalidDataException(
                    "Invalid product catalogue.");

            if (catalogue.catalogueVersion != 1)
                throw new InvalidDataException(
                    "Unsupported catalogue version.");

            return catalogue;
        }
    }
}
