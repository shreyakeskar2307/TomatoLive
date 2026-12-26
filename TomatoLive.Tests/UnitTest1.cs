
using System.ComponentModel.DataAnnotations;
using TomatoLive.DTOs;
using Xunit;

namespace TomatoLive.Tests
{
    public class ProductValidationTests
    {
        [Fact]
        public void CreateProduct_ValidData_ShouldPassValidation()
        {
            // Arrange
            var product = new CreateProductDto
            {
                Name = "Fresh Tomato",
                Price = 40,
                Quantity = 100,
                Category = "Vegetables"
            };

            // Act
            var context = new ValidationContext(product);
            var results = new List<ValidationResult>();

            bool isValid = Validator.TryValidateObject(
                product, context, results, true);

            // Assert
            Assert.True(isValid);
        }

        [Fact]
        public void CreateProduct_InvalidPrice_ShouldFailValidation()
        {
            // Arrange
            var product = new CreateProductDto
            {
                Name = "Fresh Tomato",
                Price = 0,
                Quantity = 100,
                Category = "Vegetables"
            };

            // Act
            var context = new ValidationContext(product);
            var results = new List<ValidationResult>();

            bool isValid = Validator.TryValidateObject(
                product, context, results, true);

            // Assert
            Assert.False(isValid);
        }


[Fact]
public void CreateProduct_EmptyName_ShouldFailValidation()
{
    var product = new CreateProductDto
    {
        Name = "",
        Price = 40,
        Quantity = 100,
        Category = "Vegetables"
    };

    var context = new ValidationContext(product);
    var results = new List<ValidationResult>();

    bool isValid = Validator.TryValidateObject(
        product, context, results, true);

    Assert.False(isValid);
}

[Fact]
public void CreateProduct_NegativeQuantity_ShouldFailValidation()
{
    var product = new CreateProductDto
    {
        Name = "Fresh Tomato",
        Price = 40,
        Quantity = -10,
        Category = "Vegetables"
    };

    var context = new ValidationContext(product);
    var results = new List<ValidationResult>();

    bool isValid = Validator.TryValidateObject(
        product, context, results, true);

    Assert.False(isValid);
}

    }
}
