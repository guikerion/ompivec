
import torch
import torch.nn as nn

class RMSNorm(nn.Module):
    def __init__(self, dim, eps=1e-6):
        super().__init__()
        self.weight = nn.Parameter(torch.ones(dim))
        self.eps = eps
    def forward(self, x):
        return x * torch.rsqrt(x.pow(2).mean(-1, keepdim=True) + self.eps) * self.weight

class OmvAi(nn.Module):
    def __init__(self, vocab_size=10494, dimension=128, num_heads=4, layers=2):
        super().__init__()
        self.embedding = nn.Embedding(vocab_size, dimension)
        self.attention = nn.MultiheadAttention(dimension, num_heads=num_heads, batch_first=True)
        self.ffn = nn.Sequential(nn.Linear(dimension, 512), nn.GELU(), nn.Linear(512, dimension))
        self.output = nn.Linear(dimension, vocab_size)

    def forward(self, tokens):
        x = self.embedding(tokens)
        attended, _ = self.attention(x, x, x); x = x + attended
        x = x + self.ffn(x)
        x = self.output(x)
        return x

if __name__ == '__main__':
    m = OmvAi()
    print('OmvAi params:', sum(p.numel() for p in m.parameters()))
