namespace Rbdm.Core;

/// <summary>Por que o download usa menos conexões do que a configuração pede.</summary>
public enum ConnectionLimit
{
    /// <summary>O servidor só entrega o arquivo inteiro.</summary>
    NoRanges,
    /// <summary>Sem o tamanho não há como dividir.</summary>
    UnknownSize,
    /// <summary>O servidor diz aceitar partes, mas entregou outra coisa.</summary>
    WrongParts,
    /// <summary>O servidor respondeu com erro às conexões extras (Status traz o código HTTP).</summary>
    Refused,
    /// <summary>O servidor não respondeu às conexões extras ou as derrubou.</summary>
    Dropped,
    /// <summary>O arquivo rende menos partes do que as conexões pedidas.</summary>
    SmallFile,
    /// <summary>O YouTube não aceitou o download em partes.</summary>
    VideoFallback
}

public sealed record ConnectionNotice(ConnectionLimit Reason, int Used, int Wanted, int? Status = null);
