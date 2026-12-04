using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;

namespace EMua.Helpers;

/// <summary>
/// Tự động Việt hóa toàn bộ DataAnnotations và Implicit Required chưa có ErrorMessage
/// trên toàn hệ thống (Customer, Admin, Staff).
/// </summary>
public sealed class VietnameseValidationMetadataProvider : IValidationMetadataProvider
{
    public void CreateValidationMetadata(ValidationMetadataProviderContext context)
    {
        if (context == null) return;

        foreach (var attr in context.ValidationMetadata.ValidatorMetadata)
        {
            if (attr is ValidationAttribute va &&
                string.IsNullOrEmpty(va.ErrorMessage) &&
                string.IsNullOrEmpty(va.ErrorMessageResourceName))
            {
                va.ErrorMessage = va switch
                {
                    RequiredAttribute => "Vui lòng nhập thông tin bắt buộc.",
                    EmailAddressAttribute => "Địa chỉ email không hợp lệ.",
                    PhoneAttribute => "Số điện thoại không hợp lệ.",
                    StringLengthAttribute sl when sl.MinimumLength > 0 => $"Độ dài phải từ {sl.MinimumLength} đến {sl.MaximumLength} ký tự.",
                    StringLengthAttribute sl => $"Không được vượt quá {sl.MaximumLength} ký tự.",
                    MinLengthAttribute ml => $"Phải có ít nhất {ml.Length} ký tự.",
                    MaxLengthAttribute mx => $"Không được vượt quá {mx.Length} ký tự.",
                    RangeAttribute r => $"Giá trị phải nằm trong khoảng từ {r.Minimum} đến {r.Maximum}.",
                    CompareAttribute => "Giá trị xác nhận không khớp.",
                    RegularExpressionAttribute => "Định dạng dữ liệu không hợp lệ.",
                    _ => va.ErrorMessage
                };
            }
        }
    }
}
