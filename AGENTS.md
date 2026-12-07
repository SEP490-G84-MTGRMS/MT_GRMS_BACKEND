# AGENTS.md — Quy Định Dành Cho AI Agent & Developer tại MT_GRMS_BACKEND

> **Dự án**: MT_GRMS_BACKEND (ASP.NET Core 8 Web API / Clean Architecture / EF Core Code-First)

---

## 📌 QUY CHUẨN PHÁT TRIỂN & KIỂM THỬ

1. **Kiến trúc & Thứ tự triển khai**:
   - Tuân thủ Clean Architecture (Domain / Application / Infrastructure / API), đảm bảo phân tách Multi-Tenancy và RBAC.
   - Khi thêm hoặc sửa tính năng, đảm bảo đầy đủ các tầng liên quan: Database (Fluent API / Migrations), Domain & Application (Entities, DTOs, Services, Validators), API Controllers, và Tests.
2. **Xác minh Build & Test**:
   - Trước khi kết thúc thay đổi, chạy kiểm thử thực tế:
     ```bash
     dotnet build MT_GRMS_BACKEND.sln
     dotnet test MT_GRMS_BACKEND.sln
     ```
3. **Worklog & Commit**:
   - Khi sửa code trong `src/` hoặc `tests/`, tạo file worklog trong `docs/worklogs/` và cập nhật `CHANGELOG.md` theo quy tắc Git Pre-commit Hook (xem `.agents/rules/RULE_WORKLOG_AND_COMMIT.md`).
   - Dán đường dẫn file worklog vào phần mô tả PR theo [`pull_request_template.md`](./.github/pull_request_template.md).
