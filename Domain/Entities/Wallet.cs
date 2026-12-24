using Domain.Enum;

namespace Domain.Entities;

public class Wallet(string userId, decimal balance = 0) : AuditEntity
{
    private static decimal MinimumWithdrawAmount => 5000;
    public string UserId { get; private set; } = userId;
    public decimal Balance { get; private set; } = balance;

    private readonly List<Transaction> _transactions = new();
    public IReadOnlyCollection<Transaction> Transactions => _transactions.AsReadOnly();

    public User User { get; private set; }

    public Transaction Deposit(decimal amount, string? description = null)
    {
        EnsureValid(amount);

        var transaction = new Transaction(Balance, amount, TransactionType.Deposit, Id, description);
        
        _transactions.Add(transaction);
        Balance += amount;
        transaction.TransactionCompleted();
        
        return transaction;
    }
    
    public void RefundRequest(decimal amount, string description)
    {
        EnsureValid(amount);

        var transaction = new Transaction(Balance, amount, TransactionType.RefundWithdrawRequest, Id, description);
        
        _transactions.Add(transaction);
        Balance += amount;
        transaction.TransactionCompleted();
    }

    public Transaction Withdraw(decimal amount)
    {
        EnsureValid(amount);
        EnsureCovered(amount);

        if (amount < MinimumWithdrawAmount)
        {
            throw new BadRequestException($"The amount must be at least {MinimumWithdrawAmount}. Current Amount: {amount}.");
        }

        var transaction = new Transaction(Balance, amount, TransactionType.Withdraw, Id);
        _transactions.Add(transaction);
        Balance -= amount;
        transaction.TransactionCompleted();
        
        return transaction;
    }

    public string Transfer(Wallet receiveWallet, decimal amount, string description)
    {
        if (receiveWallet.Id == Id)
        {
            throw new BadRequestException("Can't transfer to the same wallet.");
        }

        return Send(receiveWallet, amount, description, TransactionType.Transfer, TransactionType.Receive);
    }

    /// <summary>The balance goes down before the receiver gets the money, so it also works when both are the same wallet.</summary>
    private string Send(Wallet receiveWallet, decimal amount, string description, TransactionType sentAs,
        TransactionType receivedAs)
    {
        EnsureValid(amount);
        EnsureCovered(amount);

        var transaction = new Transaction(Balance, amount, sentAs, Id, description);
        _transactions.Add(transaction);
        Balance -= amount;
        transaction.Ref(receiveWallet.Receive(amount, description, transaction.TransactionCode, receivedAs));
        transaction.TransactionCompleted();
        return transaction.TransactionCode;
    }

    private string Receive(decimal amount, string description, string refTransactionCode, TransactionType transactionType = TransactionType.Receive)
    {
        var transaction = new Transaction(Balance, amount, transactionType, Id, description);
        transaction.Ref(refTransactionCode);
        _transactions.Add(transaction);
        Balance += amount;
        transaction.TransactionCompleted();
        return transaction.TransactionCode;
    }
    
    public string ThirdPartyPay(Wallet poolFund, decimal amount, string description)
    {
        EnsureValid(amount);

        var transaction = new Transaction(Balance, amount, TransactionType.ThirdPartyPayment, Id, description);
        _transactions.Add(transaction);
        transaction.Ref(poolFund.Receive(amount, description, transaction.TransactionCode));
        transaction.TransactionCompleted();
        return transaction.TransactionCode;
    }
    
    public string PayInApp(Wallet poolFund, decimal amount, string description) =>
        Send(poolFund, amount, description, TransactionType.Payment, TransactionType.Receive);
    
    public string Refund(Wallet receiveWallet, decimal amount, string description) =>
        Send(receiveWallet, amount, description, TransactionType.Transfer, TransactionType.Refund);

    private static void EnsureValid(decimal amount)
    {
        if (amount <= 0 || amount != Money.RoundToDong(amount))
        {
            throw new BadRequestException("The amount must be a whole number greater than zero.");
        }
    }

    private void EnsureCovered(decimal amount)
    {
        if (Balance < amount)
        {
            throw new ConflictException($"Insufficient funds!. Balance: {Balance}.");
        }
    }
}