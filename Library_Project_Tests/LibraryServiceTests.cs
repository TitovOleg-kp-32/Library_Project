using Library_Project.Model;
using Library_Project.Models;
using Library_Project.Services;
using Library_Project.Services.Interfaces;
using Moq;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Library_Project_Tests
{
    public class LibraryServiceTests
    {
        private readonly Mock<IBookRepository> _bookRepo = new();
        private readonly Mock<IMemberService> _member = new();
        private readonly Mock<INotificationService> _notification = new();
        private readonly Mock<IAuditService> _audit = new();
        private readonly Mock<IBorrowRepository> _borrowRepo = new();
        private readonly Mock<IFineService> _fineService = new();

        private LibraryService CreateService()
        {
            return new LibraryService(
                _bookRepo.Object,
                _member.Object,
                _notification.Object,
                _audit.Object,
                _borrowRepo.Object,
                _fineService.Object
            );
        }

        // R1. Назва >= 3
        [Fact]
        public void Requirement01_TitleTooShort_ShouldThrowArgumentException()
        {
            // Arrange
            var service = CreateService();

            // Act & Assert
            Assert.Throws<ArgumentException>(() => service.AddBook("AB", 1));
        }

        // R2. Максимум 100 примірників
        [Fact]
        public void Requirement02_CopiesGreaterThan100_ShouldThrowArgumentException()
        {
            // Arrange
            var service = CreateService();

            // Act & Assert
            Assert.Throws<ArgumentException>(() => service.AddBook("Valid title", 101));
        }

        // R3. Бібліотека ≤ 500 примірників загалом
        [Fact]
        public void Requirement03_AddingBooksBeyondCapacity_ShouldThrowInvalidOperationException()
        {
            // Arrange: уже 500 примірників у бібліотеці
            var existingBooks = new List<Book>
            {
                new Book { Title = "Book A", Copies = 250, IsReferenceOnly = false },
                new Book { Title = "Book B", Copies = 250, IsReferenceOnly = false }
            };

            _bookRepo.Setup(r => r.GetAllBooks()).Returns(existingBooks);

            var service = CreateService();

            // Act & Assert
            Assert.Throws<InvalidOperationException>(() =>
                service.AddBook("Extra book", 1));
        }

        // R4. Довідкові книги не видаються
        [Fact]
        public void Requirement04_ReferenceBookCannotBeBorrowed_ShouldThrowInvalidOperationException()
        {
            // Arrange
            int memberId = 1;
            string title = "Reference book";

            _member.Setup(m => m.GetMember(memberId))
                   .Returns(new Member { Id = memberId, Status = "Active", HasOverdueBooks = false });

            _bookRepo.Setup(r => r.FindBook(title))
                     .Returns(new Book
                     {
                         Title = title,
                         Copies = 1,
                         IsReferenceOnly = true
                     });

            var service = CreateService();

            // Act & Assert
            Assert.Throws<InvalidOperationException>(() =>
                service.BorrowBook(memberId, title));
        }

        // R5. Термін видачі = 14 днів
        [Fact]
        public void Requirement05_BorrowBook_ShouldSetDueDateToPlus14Days()
        {
            // Arrange
            int memberId = 1;
            string title = "Normal book";

            _member.Setup(m => m.GetMember(memberId))
                   .Returns(new Member { Id = memberId, Status = "Active", HasOverdueBooks = false });

            _bookRepo.Setup(r => r.FindBook(title))
                     .Returns(new Book
                     {
                         Title = title,
                         Copies = 1,
                         IsReferenceOnly = false
                     });

            _borrowRepo.Setup(r => r.GetActiveBorrows(memberId))
                       .Returns(new List<BorrowRecord>());

            BorrowRecord savedBorrow = null;
            _borrowRepo.Setup(r => r.SaveBorrow(It.IsAny<BorrowRecord>()))
                       .Callback<BorrowRecord>(b => savedBorrow = b);

            var service = CreateService();

            // Act
            var result = service.BorrowBook(memberId, title);

            // Assert
            Assert.True(result);
            Assert.NotNull(savedBorrow);

            var days = (savedBorrow.DueDate.Date - savedBorrow.BorrowDate.Date).TotalDays;
            Assert.Equal(14, days);
        }

        // R6. Повернення після терміну → IsLate = true
        [Fact]
        public void Requirement06_ReturningAfterDueDate_ShouldMarkBorrowAsLate()
        {
            // Arrange
            int memberId = 1;
            string title = "Late book";

            var borrow = new BorrowRecord
            {
                MemberId = memberId,
                Title = title,
                BorrowDate = DateTime.Now.AddDays(-20),
                DueDate = DateTime.Now.AddDays(-10),
                Returned = false,
                IsLate = false
            };

            _borrowRepo.Setup(r => r.GetBorrowRecord(memberId, title))
                       .Returns(borrow);

            _bookRepo.Setup(r => r.FindBook(title))
                     .Returns(new Book
                     {
                         Title = title,
                         Copies = 0,
                         IsReferenceOnly = false
                     });

            _borrowRepo.Setup(r => r.GetActiveBorrows(memberId))
                       .Returns(new List<BorrowRecord>());

            var service = CreateService();

            // Act
            var result = service.ReturnBook(memberId, title, signatureConfirmed: true);

            // Assert
            Assert.True(result);
            Assert.True(borrow.IsLate);
        }

        // R7. Член може мати максимум 5 активних позичень
        [Fact]
        public void Requirement07_MemberWithFiveActiveBorrows_CannotBorrowSixthBook()
        {
            // Arrange
            int memberId = 1;
            string title = "Extra book";

            _member.Setup(m => m.GetMember(memberId))
                   .Returns(new Member { Id = memberId, Status = "Active", HasOverdueBooks = false });

            _bookRepo.Setup(r => r.FindBook(title))
                     .Returns(new Book
                     {
                         Title = title,
                         Copies = 1,
                         IsReferenceOnly = false
                     });

            var active = Enumerable.Range(0, 5)
                                   .Select(i => new BorrowRecord
                                   {
                                       MemberId = memberId,
                                       Title = "Book " + i,
                                       BorrowDate = DateTime.Now.AddDays(-1),
                                       DueDate = DateTime.Now.AddDays(13),
                                       Returned = false
                                   })
                                   .ToList();

            _borrowRepo.Setup(r => r.GetActiveBorrows(memberId))
                       .Returns(active);

            var service = CreateService();

            // Act & Assert
            Assert.Throws<InvalidOperationException>(() =>
                service.BorrowBook(memberId, title));
        }

        // R8. Член з простроченими книгами не може позичати
        [Fact]
        public void Requirement08_MemberWithOverdueBooks_CannotBorrow()
        {
            // Arrange
            int memberId = 1;
            string title = "Any book";

            _member.Setup(m => m.GetMember(memberId))
                   .Returns(new Member
                   {
                       Id = memberId,
                       Status = "Active",
                       HasOverdueBooks = true
                   });

            var service = CreateService();

            // Act & Assert
            Assert.Throws<InvalidOperationException>(() =>
                service.BorrowBook(memberId, title));
        }

        // R9. Призупинений член не може позичати
        [Fact]
        public void Requirement09_SuspendedMember_CannotBorrow()
        {
            // Arrange
            int memberId = 1;
            string title = "Any book";

            _member.Setup(m => m.GetMember(memberId))
                   .Returns(new Member
                   {
                       Id = memberId,
                       Status = "Suspended",
                       HasOverdueBooks = false
                   });

            var service = CreateService();

            // Act & Assert
            Assert.Throws<InvalidOperationException>(() =>
                service.BorrowBook(memberId, title));
        }

        // R10. Повернення без "цифрового підпису" заборонено
        [Fact]
        public void Requirement10_ReturnWithoutSignature_ShouldThrowInvalidOperationException()
        {
            // Arrange
            var service = CreateService();

            // Act & Assert
            Assert.Throws<InvalidOperationException>(() =>
                service.ReturnBook(memberId: 1, title: "Any", signatureConfirmed: false));
        }

        // R11. Позичання створює BorrowRecord у сховищі
        [Fact]
        public void Requirement11_SuccessfulBorrow_ShouldCreateBorrowRecord()
        {
            // Arrange
            int memberId = 1;
            string title = "Book";

            _member.Setup(m => m.GetMember(memberId))
                   .Returns(new Member { Id = memberId, Status = "Active", HasOverdueBooks = false });

            _bookRepo.Setup(r => r.FindBook(title))
                     .Returns(new Book
                     {
                         Title = title,
                         Copies = 1,
                         IsReferenceOnly = false
                     });

            _borrowRepo.Setup(r => r.GetActiveBorrows(memberId))
                       .Returns(new List<BorrowRecord>());

            BorrowRecord savedBorrow = null;
            _borrowRepo.Setup(r => r.SaveBorrow(It.IsAny<BorrowRecord>()))
                       .Callback<BorrowRecord>(b => savedBorrow = b);

            var service = CreateService();

            // Act
            var result = service.BorrowBook(memberId, title);

            // Assert
            Assert.True(result);
            Assert.NotNull(savedBorrow);
            Assert.Equal(memberId, savedBorrow.MemberId);
            Assert.Equal(title, savedBorrow.Title);
        }

        // R12. Не можна позичити те саме видання двічі (для того ж члена)
        [Fact]
        public void Requirement12_MemberCannotBorrowSameBookTwice()
        {
            // Arrange
            int memberId = 1;
            string title = "Same book";

            _member.Setup(m => m.GetMember(memberId))
                   .Returns(new Member { Id = memberId, Status = "Active", HasOverdueBooks = false });

            _bookRepo.Setup(r => r.FindBook(title))
                     .Returns(new Book
                     {
                         Title = title,
                         Copies = 2,
                         IsReferenceOnly = false
                     });

            var active = new List<BorrowRecord>
            {
                new BorrowRecord
                {
                    MemberId = memberId,
                    Title = title,
                    BorrowDate = DateTime.Now.AddDays(-1),
                    DueDate = DateTime.Now.AddDays(13),
                    Returned = false
                }
            };

            _borrowRepo.Setup(r => r.GetActiveBorrows(memberId))
                       .Returns(active);

            var service = CreateService();

            // Act & Assert
            Assert.Throws<InvalidOperationException>(() =>
                service.BorrowBook(memberId, title));
        }

        // R13. Усі позичання логуються в аудиті + надсилається NotifyBorrow
        [Fact]
        public void Requirement13_SuccessfulBorrow_ShouldLogAuditAndNotifyBorrow()
        {
            // Arrange
            int memberId = 1;
            string title = "Audited book";

            _member.Setup(m => m.GetMember(memberId))
                   .Returns(new Member { Id = memberId, Status = "Active", HasOverdueBooks = false });

            _bookRepo.Setup(r => r.FindBook(title))
                     .Returns(new Book
                     {
                         Title = title,
                         Copies = 1,
                         IsReferenceOnly = false
                     });

            _borrowRepo.Setup(r => r.GetActiveBorrows(memberId))
                       .Returns(new List<BorrowRecord>());

            _borrowRepo.Setup(r => r.SaveBorrow(It.IsAny<BorrowRecord>()));

            var service = CreateService();

            // Act
            var result = service.BorrowBook(memberId, title);

            // Assert
            Assert.True(result);
            _audit.Verify(a => a.LogBorrow(memberId, title), Times.Once);
            _notification.Verify(n => n.NotifyBorrow(memberId, title), Times.Once);
        }

        // R14. Повернення останньої книги → NotifyAllReturned
        [Fact]
        public void Requirement14_ReturningLastActiveBook_ShouldNotifyAllReturned()
        {
            // Arrange
            int memberId = 1;
            string title = "Only book";

            var borrow = new BorrowRecord
            {
                MemberId = memberId,
                Title = title,
                BorrowDate = DateTime.Now.AddDays(-10),
                DueDate = DateTime.Now.AddDays(4),
                Returned = false
            };

            _borrowRepo.Setup(r => r.GetBorrowRecord(memberId, title))
                       .Returns(borrow);

            _bookRepo.Setup(r => r.FindBook(title))
                     .Returns(new Book
                     {
                         Title = title,
                         Copies = 0,
                         IsReferenceOnly = false
                     });

            // після повернення активних позичень не залишиться
            _borrowRepo.Setup(r => r.GetActiveBorrows(memberId))
                       .Returns(new List<BorrowRecord>());

            var service = CreateService();

            // Act
            var result = service.ReturnBook(memberId, title, signatureConfirmed: true);

            // Assert
            Assert.True(result);
            _notification.Verify(n => n.NotifyAllReturned(memberId), Times.Once);
        }

        // R15. Повернення книги з запізненням → ApplyFine
        [Fact]
        public void Requirement15_ReturningBookAfterDueDate_ShouldApplyFine()
        {
            // Arrange
            int memberId = 1;
            string title = "Penalty book";

            var borrow = new BorrowRecord
            {
                MemberId = memberId,
                Title = title,
                BorrowDate = DateTime.Now.AddDays(-20),
                DueDate = DateTime.Now.AddDays(-5),
                Returned = false,
                IsLate = false
            };

            _borrowRepo.Setup(r => r.GetBorrowRecord(memberId, title))
                       .Returns(borrow);

            _bookRepo.Setup(r => r.FindBook(title))
                     .Returns(new Book
                     {
                         Title = title,
                         Copies = 0,
                         IsReferenceOnly = false
                     });

            _borrowRepo.Setup(r => r.GetActiveBorrows(memberId))
                       .Returns(new List<BorrowRecord>());

            var service = CreateService();

            // Act
            var result = service.ReturnBook(memberId, title, signatureConfirmed: true);

            // Assert
            Assert.True(result);
            _fineService.Verify(f => f.ApplyFine(memberId, title), Times.Once);
        }
    }
}
