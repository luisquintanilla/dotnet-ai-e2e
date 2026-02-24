"""Sentiment analysis service using HuggingFace transformers."""

import logging
from contextlib import asynccontextmanager

from fastapi import FastAPI
from pydantic import BaseModel
from transformers import pipeline

logger = logging.getLogger(__name__)

sentiment_pipeline = None

@asynccontextmanager
async def lifespan(app: FastAPI):
    global sentiment_pipeline
    logger.info("Loading sentiment analysis model...")
    sentiment_pipeline = pipeline("sentiment-analysis")
    logger.info("Model loaded successfully.")
    yield
    logger.info("Shutting down sentiment service.")

app = FastAPI(title="Contoso Sentiment Analyzer", lifespan=lifespan)

class AnalyzeRequest(BaseModel):
    text: str

class AnalyzeResponse(BaseModel):
    label: str  # "POSITIVE" or "NEGATIVE"
    score: float  # confidence 0.0-1.0

@app.post("/analyze", response_model=AnalyzeResponse)
async def analyze(request: AnalyzeRequest):
    result = sentiment_pipeline(request.text)
    return AnalyzeResponse(
        label=result[0]["label"],
        score=result[0]["score"],
    )

@app.get("/health")
async def health():
    return {"status": "healthy", "model_loaded": sentiment_pipeline is not None}
